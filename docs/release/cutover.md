# The v2.0.0 cutover — the runbook

This runbook replaces the published Python 1.x line with the C# 2.0 line, in the
**same GitHub repository**. It was rewritten on 2026-12-03 to the force-push
variant (the user's decision): the repo is renamed, the Python history is
preserved on a branch, and `main` is replaced. There is no archive step and no
second repository. The plan text this amends is
`docs/history/plans/2026-12-02-fb-dump-phase5-parity-release.md` (Task 42), kept
as history.

> **HARD CONSTRAINT — read first.**
> The differential harness runs Python 1.x out of the local clone
> `~/Projects/firebird-dump-schema-deprecated` — that clone is the parity
> oracle ([tools/parity/README.md](https://github.com/deliciousNesquik/firebird-dump-schema/blob/v2.0.0/tools/parity/README.md),
> preserved at the tag). Every step below
> from step 2 on happens **only after** the Phase 5 exit gate (the whole suite
> green, the parity harness at zero unexpected diffs, everything committed) and
> after `v2.0.0` exists as a **local** tag — never before. Until then the clone
> stays untouched.

`gh` is **not** installed on this machine: every GitHub-side step below carries
its web-UI path. (If you install `gh` later and prefer scripting, the same steps
map to `gh repo rename` / `gh run watch` / `gh release view` — none of them is
required.)

## 1. Gate + tag (local)

Run the Phase 5 exit gate (the whole suite, the parity harness, the publish
proof) and land its evidence commit. Then, from the repo root:

```bash
git add CODE_OF_CONDUCT.md && git commit -m "docs: the CoC's enforcement contact"
# the user's own pending contact edit — it must be in the tree v2.0.0 tags
# (skip if already committed)
git tag -a v2.0.0 -m "fb-dump 2.0.0"
git tag -l 'v*'                 # v2.0.0 shows; the working tree is clean — the CoC contact edit above is in it
```

The release workflow refuses a tag whose number does not match the binary's own
`--version` byte for byte (`fb-dump 2.0.0`), and refuses a tag without
`docs/release/v2.0.0.md` — both are satisfied by this tree.

## 2. On GitHub: the rename (manual — web UI)

1. Open <https://github.com/deliciousNesquik/fb-dump> → **Settings** →
   **General** → **Repository name** → change it to
   **`firebird-dump-schema`** → **Rename** → confirm. (Typo guard: the account
   is `deliciousNesquik`.)
2. **NO archive, NO new repository.** This variant replaces the content *in*
   the existing repo — stars, watchers, issues and releases are properties of
   the repository and survive both the rename and the force-push below.
   GitHub redirects the old URL automatically and keeps redirecting (no new
   repo is created under the old name).
3. **While in Settings: enable Pages for GitHub Actions** — **Settings** →
   **Pages** → **Build and deployment** → **Source** → **GitHub Actions**.
   The push carries `docs/` and `.github/workflows/docs.yml`; its deploy job
   publishes the documentation site, and without this setting the first
   `docs` run is red (the Pages API answers 404 until a source is chosen)
   and the README's Documentation link stays dead.

If the rename is skipped, the kit's ~15 `deliciousNesquik/firebird-dump-schema`
slug references (README, LICENSE, docs site) must be swapped to
`deliciousNesquik/fb-dump` before step 3 pushes.

## 3. Preserve the Python history, then replace main (local, in order)

```bash
# from the deprecated clone — a branch that keeps the final Python state browsable:
cd ~/Projects/firebird-dump-schema-deprecated
git push https://github.com/deliciousNesquik/firebird-dump-schema.git 896c635:refs/heads/python-1x-legacy
# the remote's v1.0.0–v1.2.2 tags already pin the tagged snapshots (v1.2.2 == 896c635,
# whose ancestry is the entire Python history) and the old 1.x releases keep their
# downloads — leave them in place.

# then the hard replace, from the C# repo:
cd ~/Projects/firebird-dump-schema
git remote add origin https://github.com/deliciousNesquik/firebird-dump-schema.git
# (if a remote named origin exists already: git remote set-url origin <url>)
git push -f origin main                       # the content replaces; stars stay
git push origin v2.0.0                        # fires release.yml (first real proof)
```

The `main` push fires `ci.yml` (first real proof of the 3-OS matrix) and the
tag push fires `release.yml`. Watch both runs in the **Actions** tab:
<https://github.com/deliciousNesquik/firebird-dump-schema/actions> — a red job
stays red (`fail-fast: false`), which is the point.

## 4. Verify the Release

`release.yml` creates the Release from the tag. Verify at
<https://github.com/deliciousNesquik/firebird-dump-schema/releases/tag/v2.0.0>:

- the notes match `docs/release/v2.0.0.md`;
- the three zips (`fb-dump-2.0.0-linux-x64.zip`, `fb-dump-2.0.0-osx-arm64.zip`,
  `fb-dump-2.0.0-win-x64.zip`) and `SHA256SUMS.txt` download;
- the checksums verify locally after downloading (`sha256sum -c` /
  `shasum -a 256 -c`).

Then the post-push checklist, in order:

- [ ] **ci.yml green on all three OS** (Actions tab) — one red OS is visible,
      not hidden.
- [ ] **release.yml green** — the release exists with the three zips +
      `SHA256SUMS.txt`.
- [ ] **win-x64 runs**: on a Windows machine at hand, unpack and run
      `fb-dump.exe --version` → `fb-dump 2.0.0` (the one RID whose *execution*,
      not just its publish, has no local proof — note the result).
- [ ] **The rename redirects**: the old
      <https://github.com/deliciousNesquik/fb-dump> URL lands on the renamed
      repo; the default branch is `main`; the `python-1x-legacy` branch is
      browsable (branch dropdown).
- [ ] **The oracle's afterlife**: a fresh clone answers 1.x:

  ```bash
  git clone -b python-1x-legacy https://github.com/deliciousNesquik/firebird-dump-schema.git <tmp>/fb-legacy-check
  cd <tmp>/fb-legacy-check && uv run fb-dump --version    # fb-dump 1.2.2
  ```

## 5. Local cleanup (ONLY after steps 2–4 verified)

Copy anything worth keeping out of the deprecated clone first:

- `docs/superpowers/plans/*.md` are already copied — by this repo's Task 42 —
  into [docs/history/plans/](../history/plans/);
- `.superpowers/sdd/*/` task reports are working notes — the user decides:
  archive a zip somewhere or drop them;
- the untracked strays (`RELEASE-v*.md`, `ARTICLE-part*.html`,
  `repomix-output.xml`, the modified `.gitignore`) are the user's call, item by
  item.

Then delete the clone:

```bash
rm -rf ~/Projects/firebird-dump-schema-deprecated
```

Future parity runs re-clone the oracle from the preserved branch. The harness
itself retired from `main` after the release and lives at the
[v2.0.0 tag](https://github.com/deliciousNesquik/firebird-dump-schema/tree/v2.0.0/tools/parity) —
take it from a worktree there:

```bash
git clone -b python-1x-legacy https://github.com/deliciousNesquik/firebird-dump-schema.git
```
