# GitHub pull requests and verified commits

- Create a pull request only when the user explicitly requests one. A request to commit or push does not authorize opening a pull request. Work on a dedicated branch and push only that branch. For requested pull requests, target `main` unless the task specifies another base. Never push directly to the base branch.
- When merging is authorized, wait for required reviews and checks to pass. Use **Create a merge commit** in GitHub's web interface so GitHub signs the merge commit. Do not merge locally and push the result.
- After merging, confirm that GitHub shows **Verified** on the resulting merge commit. If that merge option is unavailable or the badge is missing, report it instead of bypassing the workflow.

**Verified** refers to a commit signature. It is separate from CI status and applies only to the signed commit. Sign individual branch commits with a GitHub-recognized key when available.

## Format C# before committing

Before every commit that changes C# files, apply the repository `.editorconfig` rules from the repository root. Run these commands in order with the .NET SDK.

```sh
dotnet format style WorshipInc.Next.slnx --diagnostics IDE0011 IDE2003 --severity info
dotnet format analyzers tools/Formatting/Formatting.csproj --diagnostics SA1516 --severity info
dotnet format whitespace tools/Formatting/Formatting.csproj
```

The formatting project supplies StyleCop for blank lines between members and includes the iPad and legacy reader sources. It stays outside the application build.

Review the diff and stage only intended changes. Use `--include` with the relevant file paths to protect unrelated work. Repeat the commands with `--verify-no-changes` to check formatting before committing.
