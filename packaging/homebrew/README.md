# Homebrew

The formula installs the release's native binary as `fb-dump` on PATH — Homebrew unpacks the zip
and moves the binary into `$(brew --prefix)/bin`.

## One-time: the tap repository

The formula lives in a tap — a small repository named `homebrew-tap` under the owner's account.
Create `deliciousNesquik/homebrew-tap` on GitHub and put the formula at
`Formula/firebird-dump-schema.rb` there (this repository does not carry the tap itself: a formula
must live in a tap for `brew install <owner>/tap/<formula>` to resolve).

```bash
git clone https://github.com/deliciousNesquik/homebrew-tap.git ../homebrew-tap
packaging/homebrew/update-formula.sh <version> > ../homebrew-tap/Formula/firebird-dump-schema.rb
cd ../homebrew-tap && git add Formula && git commit -m "firebird-dump-schema <version>" && git push
```

Users then install with:

```bash
brew install deliciousNesquik/tap/firebird-dump-schema
```

## Every release

```bash
packaging/homebrew/update-formula.sh <version> > ../homebrew-tap/Formula/firebird-dump-schema.rb
cd ../homebrew-tap && git commit -am "firebird-dump-schema <version>" && git push
```

The script reads the release's `SHA256SUMS.txt`, so the run it needs is the release being published.
Releases before 2.2.0 carry no `osx-x64` zip: the script refuses them — Intel Macs install 2.2.0 or
newer from the tap, or build 2.1.0 from source.
