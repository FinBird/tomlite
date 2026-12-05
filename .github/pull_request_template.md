## Summary

<!-- Describe what this PR changes and why. -->

## Verification

- [ ] `dotnet build -c Release -warnaserror`
- [ ] `dotnet format --no-restore --verify-no-changes --severity warn` (with `Configuration=Release`)
- [ ] `dotnet test -c Release --no-build --no-restore`
- [ ] Functional fuzz / examples / AOT checks (if applicable)
