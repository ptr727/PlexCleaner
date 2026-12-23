# .NET Project Configuration

1. **Target framework and SDK line**: the repository's own line, .NET 10.0 for the fleet default (`<TargetFramework>net10.0</TargetFramework>`).
   The root `global.json` `sdk` block selects the same line (`"version": "10.0.100"`,
   `"rollForward": "latestFeature"`, `"allowPrerelease": false`). See `SKILL.md`'s "Central build
   and package configuration". `LangVersion` stays unset, so the C# version follows the TFM. A
   `netstandard` analyzer or source-generator project is one exception, and that section says what
   it sets. The TFM, the `sdk` major, the devcontainer image tag, and that analyzer project's fixed
   `LangVersion` move together. A multi-targeted project leaves `LangVersion` unset, outside a
   `netstandard` target's own group, which moves only with its lowest .NET target framework. That
   section says what the group sets, and how the project suppresses an analyzer whose fix its
   lowest target framework cannot compile. The line is the repository's own, so it may lead or lag the hub's
   `global.json` baseline, and a resync never changes the repository's `sdk.version`. The hub's
   `setup-dotnet` steps install whatever line the repo's own `global.json` selects.
2. **AOT compatibility**: `<IsAotCompatible>true</IsAotCompatible>` unconditionally, and
   `<VerifyReferenceAotCompatibility>true</VerifyReferenceAotCompatibility>` only in a
   `<PropertyGroup Condition="'$(PublishAot)' == 'true'">`. That group is placed in the `.csproj` after
   the `.csproj` sets `PublishAot` or in `Directory.Build.targets`, never in `Directory.Build.props`.
   `Directory.Build.props` is imported before the project body and so never sees a `PublishAot` the
   `.csproj` sets. Reference
   verification reports `IL3058` for every referenced assembly that lacks `IsAotCompatible` metadata
   set to `true`. `TreatWarningsAsErrors` turns that into a failed build on any such
   dependency, so reference verification runs only where an AOT publish needs it.
3. **Assembly information**: use semantic versioning, include SourceLink
   (`<PublishRepositoryUrl>true</PublishRepositoryUrl>`), embed untracked sources
   (`<EmbedUntrackedSources>true</EmbedUntrackedSources>`).
4. **Internal visibility**: use `InternalsVisibleTo` for test and benchmark access (adapt the
   project names to your repo's test/benchmark projects):

   ```xml
   <ItemGroup>
     <InternalsVisibleTo Include="YourBenchmarkProject" />
     <InternalsVisibleTo Include="YourTestProject" />
   </ItemGroup>
   ```

5. **Nullable and XML documentation**: `<Nullable>enable</Nullable>`,
   `<GenerateDocumentationFile>true</GenerateDocumentationFile>` (see `references/conventions.md`
   for the XML documentation format and which projects may opt out).
