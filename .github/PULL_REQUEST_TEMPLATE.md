## Summary

<!-- Briefly describe what this PR changes and why. -->

## Related Issue

<!-- e.g. Fixes #123 -->

## Type of Change

- [ ] Bug fix
- [ ] Feature or workflow improvement
- [ ] Documentation
- [ ] Tests / CI
- [ ] Refactor / cleanup (no behavior change)

## Testing

Describe how you verified these changes:

- [ ] `dotnet build .\Orbit.csproj` succeeds with 0 warnings and 0 errors
- [ ] Ran `Orbit.dll --test foundation,notifications,release,templates`
- [ ] Ran other relevant `--test` sections (list below, if applicable)
- [ ] Verified Store build configuration if touching `ORBIT_STORE`/packaging (`dotnet build .\Orbit.csproj -p:DistributionChannel=Store`)
- [ ] Manually tested UI / Explorer drag-and-drop / keyboard behavior (if applicable)

## Contributor Checklist

- [ ] I kept changes focused and avoided unrelated edits.
- [ ] I did not introduce telemetry/analytics, silent external tool installs, or upgrade `PDFsharp` past `6.2.4`.
- [ ] I updated documentation if behavior, CLI options, or setup steps changed.
- [ ] By submitting this pull request, I agree that my contribution is licensed under the [GNU GPLv3](https://github.com/bettercallsoham/orbit/blob/main/LICENSE).
