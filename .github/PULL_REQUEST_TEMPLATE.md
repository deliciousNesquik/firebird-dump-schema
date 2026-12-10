<!-- One subject per PR. The commit subject states what changed; this body says why. -->

## What changed

## Why
<!-- Link the issue: "Fixes #123". Larger changes were discussed in an issue first. -->

## Checklist

- [ ] `dotnet build` — 0 warnings
- [ ] `dotnet test` — the whole serial suite passes (a filter alone does not count)
- [ ] Golden bytes changed only as a reviewed change, never regenerated in passing
- [ ] The output contract holds: explicit `\n`, `InvariantCulture` numbers, ordinal names, read-only NO WAIT transactions
- [ ] Docs updated where the change is user-visible (`README.md`, the docs site, `GLOSSARY.md` terms); a significant decision got an ADR in `docs/adr/`
- [ ] Commit subjects are conventional and carry no AI mentions
- [ ] I have read the [Code of Conduct](CODE_OF_CONDUCT.md), and my contribution is licensed under the repository's [MIT license](LICENSE.md)
