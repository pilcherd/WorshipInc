# GitHub pull requests and verified commits

- Submit every code change through a GitHub pull request. Work on a dedicated branch, push only that branch, and target `main` unless the task specifies another base. Never push directly to the base branch.
- When merging is authorized, wait for required reviews and checks to pass. Use **Create a merge commit** in GitHub's web interface so GitHub signs the merge commit. Do not merge locally and push the result.
- After merging, confirm that GitHub shows **Verified** on the resulting merge commit. If that merge option is unavailable or the badge is missing, report it instead of bypassing the workflow.

**Verified** refers to a commit signature. It is separate from CI status and applies only to the signed commit. Sign individual branch commits with a GitHub-recognized key when available.
