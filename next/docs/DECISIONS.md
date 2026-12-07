# Decisions

One numbered line each, with its reason. A SHOULD rule of the base that JulOS does not follow stands here (see CLAUDE.md, rule 1).

1. **OPS-01/OPS-02 exception (owner, 2026-12-07).** JulOS will run as the user of the graphic session and mount the host's upload and backup folders (the agent socket and the photo folder), which the one-container, volumes-only rule does not allow. Not built yet; it comes with the steps that need it. Reason: the desktop, the host agent and the photo folder live on the host, and JulOS cannot reach them from a plain container.
2. **SSH.NET is a JulOS-only package beyond CODE-02 (owner, 2026-12-07).** It carries the terminal and SFTP. It is added in the remote and files steps, not before. Reason: the base writes no SSH itself and must not carry a package that only one app needs.
3. **PAGE-01 exception "workspace" (owner, 2026-12-07).** Desktop, remote picture, terminal and file explorer are script by nature. The exception is being added to the base; JulOS uses it once the base has it. Every other JulOS page is an ordinary server page.
4. **Passkeys come from the base (AUTH-17, base 2.0.0-dev.6).** JulOS builds no passkey code of its own. Reason: the base gives them to every app.
5. **No `.github/` in `next/`.** GitHub reads workflows and Dependabot only at the repository root, and this folder is not the root yet. The generated `build.yml` and `dependabot.yml` come back at the switch, when this folder becomes the root. Until then the check is `base/tools/check.sh` by hand.
6. **No migration yet.** The base's own tables are enough for a start page; JulOS's tables come with step 3 (the import) of `../docs/ON-BASE.md`, so none is invented here.
