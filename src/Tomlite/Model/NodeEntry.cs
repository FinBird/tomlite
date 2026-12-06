namespace Tomlite;

// ============================================================================
// Node span and ownership contract — read before changing producers or consumers.
//
// NodeEntry is the compact flat node record. All spans are byte offsets into
// TomlDocument's owned source buffer (including any BOM: offsets are absolute
// into the buffer, so a BOM is simply part of leading trivia of the first node
// or of the document preamble).
//
// A key-value statement "  key = value  # trailing\r\n" decomposes as:
//   StatementStart/Length : the whole line content INCLUDING leading whitespace
//                           on the line and the trailing comment, but
//                           EXCLUDING the line terminator (LF/CRLF).
//   NewlineStart/Length   : the line terminator bytes (0 length at EOF without
//                           a trailing newline).
//   LeadingTriviaStart/Length : the bytes from the end of the previous statement's
//                           newline (or document start) up to StatementStart;
//                           includes blank lines and whole-line comments. The
//                           statement's own indentation is in the statement span.
//   ValueStart/Length     : bytes of the value token itself (no surrounding
//                           whitespace, no trailing comment).
//   KeyStart/KeyLength    : bytes of the key text (for tables: the full header
//                           key expression inside the brackets).
//
// Table header nodes ("[a.b]" / "[[a.b]]") are Table / ArrayOfTables nodes
// whose Statement covers the full header line; their children are the keys
// defined directly inside that table.
//
// Children are stored sparsely: a table's FirstChildId links to the first
// direct child (in source order); NextSiblingId chains the rest. Dotted keys
// (a.b.c = 1) create intermediate DottedKeyTable nodes whose Statement spans
// are inherited from the leaf statement.
//
// Root pseudo-node is id 0: Kind = Table, KeyStart/KeyLength = 0.
// ============================================================================

/// <summary>Flat, compact per-node record. Offsets are absolute into the document source buffer.</summary>
internal struct NodeEntry
{
    public int ParentId;
    public int NameId;              // index into the interned key table (see TomlKeyTable), -1 for root
    public TomlKind Kind;
    public TomlNodeFlags Flags;
    public int KeyStart, KeyLength;
    public int ValueStart, ValueLength;
    public int StatementStart, StatementLength;
    public int NewlineStart, NewlineLength;
    public int LeadingTriviaStart, LeadingTriviaLength;
    public int FirstChildId, NextSiblingId;
    public int LastChildId;         // maintained for O(1) append

    public readonly bool IsDottedKeyTable => Kind == TomlKind.Table && (Flags & TomlNodeFlags.DottedKeyTable) != 0;

    public readonly bool IsHeaderNode => (Flags & TomlNodeFlags.Inline) == 0
        && (Kind == TomlKind.ArrayOfTables
            || (Kind == TomlKind.Table && (Flags & TomlNodeFlags.DefinedByHeader) != 0 && !IsDottedKeyTable));
}

/// <summary>Flags describing how a node was written in the source document.</summary>
[Flags]
internal enum TomlNodeFlags : ushort
{
    None = 0,

    /// <summary>The key was quoted in the source (basic or literal string).</summary>
    KeyQuoted = 1,

    /// <summary>This table node was created as an intermediate table of a dotted key (<c>a.b.c = 1</c>).</summary>
    DottedKeyTable = 2,

    /// <summary>This table node exists only because a deeper header (<c>[a.b]</c>) implied it.</summary>
    ImplicitTable = 4,

    /// <summary>This table was explicitly defined by a <c>[header]</c>.</summary>
    DefinedByHeader = 8,

    /// <summary>This node is an element of an array of tables (one <c>[[x]]</c> occurrence).</summary>
    ArrayElement = 16,

    /// <summary>This table was written as an inline table (<c>{ ... }</c>).</summary>
    Inline = 32,

    /// <summary>String token contains zero backslash escape sequences.</summary>
    EscapeFree = 64,
}
