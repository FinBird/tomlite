using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Tomlite.Generator
{
    internal enum MemberKind
    {
        Scalar,
        DateTime,
        Enum,
        NestedObject,
    }

    internal enum CollectionKind
    {
        None,
        Array,
        List,
        ReadOnlyList,
        ReadOnlyCollection,
    }

    /// <summary>A supported public instance property.</summary>
    internal sealed record MemberModel(
        string Name,
        string TomlKey,
        string ClrType,
        MemberKind Kind,
        CollectionKind Collection,
        bool IsNullableValue,
        bool IsNullableReference,
        bool IsInitOnly,
        bool IsNestedValueType,
        string CompanionFqn,
        EquatableArray<string> EnumMembers);

    /// <summary>A public instance property that was excluded, with the reason why.</summary>
    internal sealed record ExcludedMember(string Name, string TypeDisplay, string Reason);

    /// <summary>
    /// Fully resolved, value-equatable model for one [TomlSerializable] type.
    /// Everything the emitter needs (including diagnostic locations) is captured
    /// here so the emit stage never touches the compilation again — this is what
    /// keeps the incremental pipeline able to cache per-type results.
    /// </summary>
    internal sealed record TypeModel(
        string Namespace,
        string Name,
        string MetadataName,
        bool IsStruct,
        bool IsPublic,
        string? SkipReason,
        EquatableArray<MemberModel> Members,
        EquatableArray<ExcludedMember> Excluded,
        EquatableArray<Location> ExcludedLocations,
        Location TypeLocation);

    /// <summary>
    /// Syntax+symbol -> <see cref="TypeModel"/> transform for the incremental pipeline.
    /// </summary>
    internal static class TomliteModelExtraction
    {
        private const string AttributeFullName = "Tomlite.TomlSerializableAttribute";
        private const string PropertyNameAttributeFullName = "Tomlite.TomlPropertyNameAttribute";
        private const string IgnoreAttributeFullName = "Tomlite.TomlIgnoreAttribute";

        public static TypeModel? Extract(GeneratorAttributeSyntaxContext context, CancellationToken ct)
        {
            var type = (INamedTypeSymbol)context.TargetSymbol;

            // Partial declarations can carry the attribute on more than one part; the
            // symbol-level attribute list aggregates them, so generate from exactly one
            // (deterministically: lowest file path, then earliest span) and drop the rest.
            if (!IsPrimaryAttributedDeclaration(type, context.TargetNode, ct))
            {
                return null;
            }

            var skipReason = GetSkipReason(type);

            var members = new List<MemberModel>();
            var excluded = new List<ExcludedMember>();
            var excludedLocations = new List<Location>();
            if (skipReason is not null)
            {
                return new TypeModel(
                    NamespaceOf(type),
                    type.Name,
                    MetadataNameOf(type),
                    type.TypeKind == TypeKind.Struct,
                    type.DeclaredAccessibility == Accessibility.Public,
                    skipReason,
                    new EquatableArray<MemberModel>(members.ToArray()),
                    new EquatableArray<ExcludedMember>(excluded.ToArray()),
                    new EquatableArray<Location>(excludedLocations.ToArray()),
                    TypeLocationOf(type));
            }

            var seenNames = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? current = type;
                 current is not null && current.SpecialType != SpecialType.System_Object;
                 current = current.BaseType)
            {
                ct.ThrowIfCancellationRequested();

                foreach (var property in current.GetMembers().OfType<IPropertySymbol>())
                {
                    // Static members, indexers, and compiler-synthesized properties (e.g. record EqualityContract) are out of scope.
                    if (property.IsStatic || property.IsIndexer || property.IsImplicitlyDeclared)
                    {
                        continue;
                    }

                    // A more derived declaration already handled this name (hiding); keep that one.
                    if (!seenNames.Add(property.Name))
                    {
                        continue;
                    }

                    if (HasAttribute(property, IgnoreAttributeFullName))
                    {
                        continue;
                    }

                    var getMethod = property.GetMethod;
                    if (getMethod is null || getMethod.DeclaredAccessibility != Accessibility.Public)
                    {
                        AddExcluded(excluded, excludedLocations, property, "no public getter");
                        continue;
                    }

                    var setMethod = property.SetMethod;
                    if (setMethod is null)
                    {
                        AddExcluded(excluded, excludedLocations, property, "no setter");
                        continue;
                    }

                    if (setMethod.DeclaredAccessibility != Accessibility.Public)
                    {
                        AddExcluded(excluded, excludedLocations, property, "setter is not public");
                        continue;
                    }

                    bool isInitOnly = setMethod.IsInitOnly || property.IsRequired;
                    string tomlKey = GetTomlKeyName(property, out bool invalidKey);
                    if (invalidKey)
                    {
                        AddExcluded(excluded, excludedLocations, property, "[TomlPropertyName] requires a non-empty string");
                        continue;
                    }

                    if (!TryMapMember(property, tomlKey, isInitOnly, out var mapped, out var excludeReason))
                    {
                        AddExcluded(excluded, excludedLocations, property, excludeReason ?? "member type is not supported");
                        continue;
                    }

                    members.Add(mapped!);
                }

                // A struct's base chain (ValueType -> object) carries no further data members.
                if (current.TypeKind == TypeKind.Struct)
                {
                    break;
                }
            }

            return new TypeModel(
                NamespaceOf(type),
                type.Name,
                MetadataNameOf(type),
                type.TypeKind == TypeKind.Struct,
                type.DeclaredAccessibility == Accessibility.Public,
                null,
                new EquatableArray<MemberModel>(members.ToArray()),
                new EquatableArray<ExcludedMember>(excluded.ToArray()),
                new EquatableArray<Location>(excludedLocations.ToArray()),
                TypeLocationOf(type));
        }

        private static bool TryMapMember(
            IPropertySymbol property,
            string tomlKey,
            bool isInitOnly,
            out MemberModel? member,
            out string? excludeReason)
        {
            ITypeSymbol propType = property.Type;
            bool isNullableValue = false;
            bool isNullableReference = propType.IsReferenceType && property.NullableAnnotation == NullableAnnotation.Annotated;

            if (propType is INamedTypeSymbol nullableNamed
                && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && nullableNamed.TypeArguments.Length == 1)
            {
                isNullableValue = true;
                isNullableReference = false;
                propType = nullableNamed.TypeArguments[0];
            }

            // 1. Collections: 1D array T[], List<T>, IReadOnlyList<T>, or IReadOnlyCollection<T>
            if (!isNullableValue && propType is IArrayTypeSymbol array)
            {
                if (array.Rank != 1)
                {
                    member = null;
                    excludeReason = "array type is not supported";
                    return false;
                }

                return TryMapCollectionElement(
                    property.Name,
                    tomlKey,
                    isNullableReference,
                    isInitOnly,
                    array.ElementType,
                    CollectionKind.Array,
                    out member,
                    out excludeReason);
            }

            if (!isNullableValue
                && propType is INamedTypeSymbol collectionNamed
                && collectionNamed.TypeArguments.Length == 1
                && TryGetCollectionKind(collectionNamed, out var collectionKind))
            {
                return TryMapCollectionElement(
                    property.Name,
                    tomlKey,
                    isNullableReference,
                    isInitOnly,
                    collectionNamed.TypeArguments[0],
                    collectionKind,
                    out member,
                    out excludeReason);
            }

            // 2. Single-value members: scalar, date/time, enum, or nested [TomlSerializable]
            if (IsSupportedScalar(propType.SpecialType))
            {
                member = new MemberModel(
                    property.Name,
                    tomlKey,
                    ClrName(propType.SpecialType),
                    MemberKind.Scalar,
                    CollectionKind.None,
                    isNullableValue,
                    isNullableReference,
                    isInitOnly,
                    false,
                    "",
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            if (TryGetDateTimeClrType(propType, out var dtClrType))
            {
                member = new MemberModel(
                    property.Name,
                    tomlKey,
                    dtClrType,
                    MemberKind.DateTime,
                    CollectionKind.None,
                    isNullableValue,
                    false,
                    isInitOnly,
                    false,
                    "",
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            if (propType is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
            {
                return TryMapEnum(
                    property.Name,
                    tomlKey,
                    isNullableValue,
                    isNullableReference: false,
                    isInitOnly,
                    CollectionKind.None,
                    enumNamed,
                    out member,
                    out excludeReason);
            }

            if (propType is INamedTypeSymbol nestedNamed && HasAttribute(nestedNamed, AttributeFullName))
            {
                if (GetSkipReason(nestedNamed) is not null)
                {
                    member = null;
                    excludeReason = "nested [TomlSerializable] type shape is not supported";
                    return false;
                }

                member = new MemberModel(
                    property.Name,
                    tomlKey,
                    "global::" + MetadataNameOf(nestedNamed),
                    MemberKind.NestedObject,
                    CollectionKind.None,
                    isNullableValue,
                    isNullableReference,
                    isInitOnly,
                    nestedNamed.TypeKind == TypeKind.Struct,
                    CompanionFqnOf(nestedNamed),
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            member = null;
            excludeReason = "member type is not supported";
            return false;
        }

        private static bool TryMapCollectionElement(
            string propName,
            string tomlKey,
            bool isNullableReference,
            bool isInitOnly,
            ITypeSymbol elementType,
            CollectionKind collection,
            out MemberModel? member,
            out string? excludeReason)
        {
            if (IsSupportedScalar(elementType.SpecialType))
            {
                member = new MemberModel(
                    propName,
                    tomlKey,
                    ClrName(elementType.SpecialType),
                    MemberKind.Scalar,
                    collection,
                    false,
                    isNullableReference,
                    isInitOnly,
                    false,
                    "",
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            if (TryGetDateTimeClrType(elementType, out var dtClrType))
            {
                member = new MemberModel(
                    propName,
                    tomlKey,
                    dtClrType,
                    MemberKind.DateTime,
                    collection,
                    false,
                    isNullableReference,
                    isInitOnly,
                    false,
                    "",
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            if (elementType is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
            {
                return TryMapEnum(
                    propName,
                    tomlKey,
                    isNullableValue: false,
                    isNullableReference,
                    isInitOnly,
                    collection,
                    enumNamed,
                    out member,
                    out excludeReason);
            }

            if (elementType is INamedTypeSymbol nestedNamed && HasAttribute(nestedNamed, AttributeFullName))
            {
                if (GetSkipReason(nestedNamed) is not null)
                {
                    member = null;
                    excludeReason = "nested [TomlSerializable] element type is not supported";
                    return false;
                }

                member = new MemberModel(
                    propName,
                    tomlKey,
                    "global::" + MetadataNameOf(nestedNamed),
                    MemberKind.NestedObject,
                    collection,
                    false,
                    isNullableReference,
                    isInitOnly,
                    nestedNamed.TypeKind == TypeKind.Struct,
                    CompanionFqnOf(nestedNamed),
                    new EquatableArray<string>(Array.Empty<string>()));
                excludeReason = null;
                return true;
            }

            member = null;
            excludeReason = collection switch
            {
                CollectionKind.List => "List<T> element type is not supported",
                CollectionKind.ReadOnlyList => "IReadOnlyList<T> element type is not supported",
                CollectionKind.ReadOnlyCollection => "IReadOnlyCollection<T> element type is not supported",
                _ => "array type is not supported",
            };
            return false;
        }

        private static bool TryMapEnum(
            string propName,
            string tomlKey,
            bool isNullableValue,
            bool isNullableReference,
            bool isInitOnly,
            CollectionKind collection,
            INamedTypeSymbol enumType,
            out MemberModel? member,
            out string? excludeReason)
        {
            if (enumType.ContainingType is not null || enumType.IsFileLocal)
            {
                member = null;
                excludeReason = "nested or file-local enum types are not supported";
                return false;
            }

            var enumMembers = enumType.GetMembers()
                .OfType<IFieldSymbol>()
                .Where(static f => f.IsConst && f.HasConstantValue)
                .Select(static f => f.Name)
                .ToArray();

            if (enumMembers.Length == 0)
            {
                member = null;
                excludeReason = "empty enum types are not supported";
                return false;
            }

            member = new MemberModel(
                propName,
                tomlKey,
                "global::" + MetadataNameOf(enumType),
                MemberKind.Enum,
                collection,
                isNullableValue,
                isNullableReference,
                isInitOnly,
                false,
                "",
                new EquatableArray<string>(enumMembers));
            excludeReason = null;
            return true;
        }

        private static bool TryGetCollectionKind(INamedTypeSymbol named, out CollectionKind kind)
        {
            if (named.ContainingNamespace is { Name: "Generic" } ns1
                && ns1.ContainingNamespace is { Name: "Collections" } ns2
                && ns2.ContainingNamespace is { Name: "System" } ns3
                && ns3.ContainingNamespace.IsGlobalNamespace)
            {
                switch (named.Name)
                {
                    case "List":
                        kind = CollectionKind.List;
                        return true;
                    case "IReadOnlyList":
                        kind = CollectionKind.ReadOnlyList;
                        return true;
                    case "IReadOnlyCollection":
                        kind = CollectionKind.ReadOnlyCollection;
                        return true;
                }
            }

            kind = CollectionKind.None;
            return false;
        }

        private static bool TryGetDateTimeClrType(ITypeSymbol symbol, out string clrType)
        {
            if (symbol is INamedTypeSymbol named && named.ContainingType is null)
            {
                string? ns = named.ContainingNamespace.IsGlobalNamespace
                    ? null
                    : named.ContainingNamespace.ToDisplayString();

                if (ns == "Tomlite")
                {
                    switch (named.Name)
                    {
                        case "TomlLocalDate":
                        case "TomlLocalTime":
                        case "TomlLocalDateTime":
                        case "TomlOffsetDateTime":
                            clrType = "global::Tomlite." + named.Name;
                            return true;
                    }
                }
                else if (ns == "System")
                {
                    switch (named.Name)
                    {
                        case "DateOnly":
                        case "TimeOnly":
                        case "DateTime":
                        case "DateTimeOffset":
                            clrType = "global::System." + named.Name;
                            return true;
                    }
                }
            }

            clrType = "";
            return false;
        }

        private static bool HasAttribute(ISymbol symbol, string attributeFullName)
        {
            foreach (var attr in symbol.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() == attributeFullName)
                {
                    return true;
                }
            }

            return false;
        }

        private static string GetTomlKeyName(IPropertySymbol property, out bool invalid)
        {
            foreach (var attr in property.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() == PropertyNameAttributeFullName)
                {
                    if (attr.ConstructorArguments.Length == 1
                        && attr.ConstructorArguments[0].Value is string name
                        && name.Length > 0)
                    {
                        invalid = false;
                        return name;
                    }

                    invalid = true;
                    return property.Name;
                }
            }

            invalid = false;
            return property.Name;
        }

        private static bool IsPrimaryAttributedDeclaration(INamedTypeSymbol type, SyntaxNode targetNode, CancellationToken ct)
        {
            SyntaxTree? primaryTree = null;
            string? primaryFile = null;
            int primaryStart = 0;

            foreach (var application in type.GetAttributes())
            {
                ct.ThrowIfCancellationRequested();
                if (application.AttributeClass?.ToDisplayString() != AttributeFullName
                    || application.ApplicationSyntaxReference is null)
                {
                    continue;
                }

                // attribute -> attribute-list -> the declaration that carries it.
                if (application.ApplicationSyntaxReference.GetSyntax(ct)
                        is { Parent: AttributeListSyntax { Parent: TypeDeclarationSyntax declaration } })
                {
                    var tree = declaration.SyntaxTree;
                    var file = tree.FilePath;
                    int start = declaration.SpanStart;
                    if (primaryTree is null
                        || string.CompareOrdinal(file, primaryFile) < 0
                        || (file == primaryFile && start < primaryStart))
                    {
                        primaryTree = tree;
                        primaryFile = file;
                        primaryStart = start;
                    }
                }
            }

            return targetNode.SyntaxTree == primaryTree
                && targetNode.SpanStart == primaryStart;
        }

        /// <summary>
        /// Every shape that would make the companion uncompilable (or the Read contract
        /// unfulfillable) becomes a TOML0002 skip here instead of emitted broken source.
        /// </summary>
        private static string? GetSkipReason(INamedTypeSymbol type, HashSet<INamedTypeSymbol>? visited = null)
        {
            if (type.IsGenericType)
            {
                return "generic types are not supported";
            }
            if (type.TypeKind == TypeKind.Class && type.IsStatic)
            {
                return "static classes cannot be constructed for Read";
            }
            if (type.TypeKind == TypeKind.Class && type.IsAbstract)
            {
                return "abstract classes cannot be constructed for Read";
            }
            if (type.TypeKind is not (TypeKind.Class or TypeKind.Struct))
            {
                return "only classes and structs are supported";
            }
            if (type.ContainingType is not null)
            {
                return "nested types are not supported";
            }
            if (type.IsFileLocal)
            {
                return "file-local types are not supported";
            }
            bool setsRequiredMembers = false;
            if (type.TypeKind == TypeKind.Class && !HasAccessibleParameterlessConstructor(type, out setsRequiredMembers))
            {
                return "no accessible parameterless constructor";
            }
            else if (type.TypeKind == TypeKind.Struct)
            {
                setsRequiredMembers = HasSetsRequiredMembersParameterlessConstructor(type);
            }

            if (!setsRequiredMembers && HasUnmappedRequiredMembers(type, visited))
            {
                return "types with unmapped required members require a parameterless constructor marked [SetsRequiredMembers]";
            }
            return null;
        }

        private static bool HasAccessibleParameterlessConstructor(INamedTypeSymbol type, out bool setsRequiredMembers)
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (constructor.Parameters.Length == 0
                    && (constructor.DeclaredAccessibility == Accessibility.Public
                        || constructor.DeclaredAccessibility == Accessibility.Internal
                        || constructor.DeclaredAccessibility == Accessibility.ProtectedOrInternal))
                {
                    setsRequiredMembers = HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute");
                    return true;
                }
            }
            setsRequiredMembers = false;
            return false;
        }

        private static bool HasSetsRequiredMembersParameterlessConstructor(INamedTypeSymbol type)
        {
            foreach (var constructor in type.InstanceConstructors)
            {
                if (constructor.Parameters.Length == 0
                    && HasAttribute(constructor, "System.Diagnostics.CodeAnalysis.SetsRequiredMembersAttribute"))
                {
                    return true;
                }
            }
            return false;
        }

        private static bool HasUnmappedRequiredMembers(INamedTypeSymbol type, HashSet<INamedTypeSymbol>? visited)
        {
            visited ??= new HashSet<INamedTypeSymbol>(SymbolEqualityComparer.Default);
            if (!visited.Add(type))
            {
                return false;
            }

            var seenPropertyNames = new HashSet<string>(StringComparer.Ordinal);
            for (INamedTypeSymbol? current = type;
                 current is not null && current.SpecialType != SpecialType.System_Object;
                 current = current.BaseType)
            {
                foreach (var member in current.GetMembers())
                {
                    if (member is IFieldSymbol field && field.IsRequired)
                    {
                        return true;
                    }

                    if (member is IPropertySymbol prop
                        && !prop.IsStatic
                        && !prop.IsIndexer
                        && !prop.IsImplicitlyDeclared
                        && seenPropertyNames.Add(prop.Name)
                        && prop.IsRequired)
                    {
                        if (HasAttribute(prop, IgnoreAttributeFullName))
                        {
                            return true;
                        }

                        var getMethod = prop.GetMethod;
                        var setMethod = prop.SetMethod;
                        if (getMethod is null || getMethod.DeclaredAccessibility != Accessibility.Public
                            || setMethod is null || setMethod.DeclaredAccessibility != Accessibility.Public)
                        {
                            return true;
                        }

                        _ = GetTomlKeyName(prop, out bool invalidKey);
                        if (invalidKey || !CanMapRequiredPropertyType(prop.Type, visited))
                        {
                            return true;
                        }
                    }
                }

                if (current.TypeKind == TypeKind.Struct)
                {
                    break;
                }
            }
            return false;
        }

        private static bool CanMapRequiredPropertyType(ITypeSymbol propType, HashSet<INamedTypeSymbol> visited)
        {
            bool isNullableValue = false;
            if (propType is INamedTypeSymbol nullableNamed
                && nullableNamed.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T
                && nullableNamed.TypeArguments.Length == 1)
            {
                isNullableValue = true;
                propType = nullableNamed.TypeArguments[0];
            }

            if (!isNullableValue && propType is IArrayTypeSymbol array)
            {
                return array.Rank == 1 && CanMapCollectionElementType(array.ElementType, visited);
            }

            if (!isNullableValue
                && propType is INamedTypeSymbol collectionNamed
                && collectionNamed.TypeArguments.Length == 1
                && TryGetCollectionKind(collectionNamed, out _))
            {
                return CanMapCollectionElementType(collectionNamed.TypeArguments[0], visited);
            }

            return CanMapSingleValueType(propType, visited);
        }

        private static bool CanMapCollectionElementType(ITypeSymbol elementType, HashSet<INamedTypeSymbol> visited)
            => CanMapSingleValueType(elementType, visited);

        private static bool CanMapSingleValueType(ITypeSymbol typeSymbol, HashSet<INamedTypeSymbol> visited)
        {
            if (IsSupportedScalar(typeSymbol.SpecialType) || TryGetDateTimeClrType(typeSymbol, out _))
            {
                return true;
            }

            if (typeSymbol is INamedTypeSymbol enumNamed && enumNamed.TypeKind == TypeKind.Enum)
            {
                return enumNamed.ContainingType is null
                    && !enumNamed.IsFileLocal
                    && enumNamed.GetMembers().OfType<IFieldSymbol>().Any(static f => f.IsConst && f.HasConstantValue);
            }

            if (typeSymbol is INamedTypeSymbol nestedNamed && HasAttribute(nestedNamed, AttributeFullName))
            {
                return GetSkipReason(nestedNamed, visited) is null;
            }

            return false;
        }

        private static bool IsSupportedScalar(SpecialType specialType)
            => specialType is SpecialType.System_Boolean
                or SpecialType.System_Int32
                or SpecialType.System_Int64
                or SpecialType.System_Single
                or SpecialType.System_Double
                or SpecialType.System_String;

        private static string ClrName(SpecialType specialType) => specialType switch
        {
            SpecialType.System_Boolean => "bool",
            SpecialType.System_Int32 => "int",
            SpecialType.System_Int64 => "long",
            SpecialType.System_Single => "float",
            SpecialType.System_Double => "double",
            SpecialType.System_String => "string",
            _ => throw new ArgumentOutOfRangeException(nameof(specialType)),
        };

        private static void AddExcluded(
            List<ExcludedMember> excluded,
            List<Location> locations,
            IPropertySymbol property,
            string reason)
        {
            excluded.Add(new ExcludedMember(property.Name, property.Type.ToDisplayString(), reason));
            locations.Add(DeclarationLocation(property));
        }

        private static Location DeclarationLocation(ISymbol symbol)
        {
            if (symbol.DeclaringSyntaxReferences.Length > 0)
            {
                return symbol.DeclaringSyntaxReferences[0].GetSyntax().GetLocation();
            }
            return symbol.Locations.Length > 0 ? symbol.Locations[0] : Location.None;
        }

        private static string NamespaceOf(INamedTypeSymbol type)
            => type.ContainingNamespace.IsGlobalNamespace
                ? ""
                : type.ContainingNamespace.ToDisplayString();

        private static string MetadataNameOf(INamedTypeSymbol type)
        {
            var ns = NamespaceOf(type);
            return ns.Length == 0 ? type.Name : ns + "." + type.Name;
        }

        private static string CompanionFqnOf(INamedTypeSymbol type)
        {
            var ns = NamespaceOf(type);
            return ns.Length == 0
                ? $"global::{type.Name}Tomlite"
                : $"global::{ns}.{type.Name}Tomlite";
        }

        private static Location TypeLocationOf(INamedTypeSymbol type) => DeclarationLocation(type);
    }
}
