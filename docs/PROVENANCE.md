# Verify a signed source checkpoint or release

[The offline tool](../tools/stx-workflow/provenance.py) checks a **local SSH-signed,
annotated Git tag** and builds a reproducible checksum list. It does not create tags,
sign commits, submit timestamps, publish packages, or enable GitHub settings.
A signature identifies the holder of the trusted key. It does not establish legal
ownership or an earlier date for every commit in the history.

## Establish trust first

Use a trusted clone that has the tag and its Git objects, Python 3.11 or newer,
Git with SSH signing support, and OpenSSH with `ssh-keygen -Y verify`. Obtain
the expected principal and public signing key independently from the maintainer.
Check the key fingerprint out of band. No owner key is bundled or assumed here.
Put the trusted entry in a separate OpenSSH [allowed signers file](https://man.openbsd.org/ssh-keygen#ALLOWED_SIGNERS)
restricted to the Git namespace. Do not trust a key supplied only by the bundle.

Set `SIGNERS` to the absolute path to that file, `PRINCIPAL` to the expected identity,
and `TAG` to the exact local tag name. In Bash, from the repository root:

```bash
tool=tools/stx-workflow/provenance.py
trust=(--allowed-signers "$SIGNERS" --principal "$PRINCIPAL")
git -c gpg.ssh.allowedSignersFile="$SIGNERS" verify-tag "refs/tags/$TAG"
python3 -I -B "$tool" create checkpoint "$TAG" checkpoint "${trust[@]}"
python3 -I -B "$tool" verify checkpoint "$TAG" checkpoint "${trust[@]}"
```

A reviewer with an existing bundle runs only the verification commands.
The tool checks the exact tag name, direct commit target, signature and principal.
It reconstructs the raw tag and commit, the committed LICENSE, and a JSON record
of the tag object, commit, tree and license digest. It checks every file against
the sorted `SHA256SUMS.txt`. Each creation requires a new output directory.
Use quiescent inputs. Discard any incomplete output after a failure.

To check a separately SSH-signed commit, use
`git -c gpg.ssh.allowedSignersFile="$SIGNERS" verify-commit COMMIT_SHA`.
Verifying the tag does **not** mean that commit or every ancestor is individually
signed. GitHub web-flow signatures have a separate trust chain.

## Release packages

Set `TAG` to a signed release tag such as `v0.1.0-preview.1`. Currently, [release.yml](../.github/workflows/release.yml) packs **5** of the **14** packable `src/*` packages (`System.Text.Xml`, `System.Text.Xml.SourceGeneration`, `System.Text.Xml.AspNetCore`, `System.Net.Http.Xml`, and `System.Text.Xml.CoreWCF` — see [BACKLOG-AND-NEXT-STEPS.md](BACKLOG-AND-NEXT-STEPS.md) for the 9 companion packages omitted from `release.yml` vs. the full 14-package consumer verification in [verify_packages.py](../tests/System.Text.Xml.PublishSmoke/verify_packages.py)). Put the outputs of the configured release pack commands in a clean `packages` directory. Each runtime package produces both `.nupkg` and `.snupkg` symbol files; analyzer packages (`SourceGeneration`, `Analyzers`) produce only `.nupkg` files. Extra or missing package files, including a different version, cause a failure.

```bash
python3 -I -B "$tool" create release "$TAG" release-bundle "${trust[@]}" --packages packages
```

This also generates `source.tar` from the tagged commit using `git archive`.
Verify with a clean clone using the same Git version and archive attributes.
A different archive representation fails closed. This is not the GitHub download ZIP.

**The tag signs the source, not the package bytes.** Authenticate the printed
SHA-256 digest of `SHA256SUMS.txt` separately, for example through a signed
maintainer statement. Set `TRUSTED_SHA256` to that independently trusted value.
Do not obtain it only by hashing the received bundle.

```bash
python3 -I -B "$tool" verify release "$TAG" release-bundle "${trust[@]}" \
  --manifest-sha256 "$TRUSTED_SHA256"
```

This checks byte identity, not whether packages build, contain correct metadata,
or were built by a specific workflow. Run the existing package-consumer checks
and verify build attestations separately.

## Independent evidence, when available

These checks are conditional. The tool does not issue receipts or attestations.

- **OpenTimestamps:** Archive receipts outside the exact bundle inventory. In a
  separate directory put a copy of `SHA256SUMS.txt` alongside its matching
  `SHA256SUMS.txt.ots`. Check the copy against the verified bundle. Use
  `ots verify SHA256SUMS.txt.ots` with a locally validated Bitcoin Core node and
  a completed proof. Check the confirmed block height and hash. Repeat for
  `tag.txt` if separately stamped. A pending calendar receipt is not a confirmed
  block proof. Pending proofs may contact calendars; upgrade them separately with
  authorization before offline verification. A completed proof bounds when the
  committed bytes existed, not who wrote them. See the
  [OpenTimestamps client](https://github.com/opentimestamps/opentimestamps-client).
- **GitHub build provenance:** If the release workflow publishes attestations,
  check each package against the expected repository, workflow and source
  commit, not just a valid certificate. The online form below contacts GitHub.
  For offline checks use a previously downloaded bundle and trusted root as
  described in the [GitHub CLI manual](https://cli.github.com/manual/gh_attestation_verify).

```bash
repo=ChaseDRedmon/System.Text.Xml
commit=$(git rev-parse "refs/tags/$TAG^{commit}")
for file in release-bundle/*.{nupkg,snupkg}; do
  gh attestation verify "$file" --repo "$repo" --source-digest "$commit" \
    --signer-workflow "$repo/.github/workflows/release.yml" || exit 1
done
```

Run the local CLI tests with `python3 -I -B tools/stx-workflow/test_provenance.py -v`.
They use disposable fixture repositories, temporary test keys and synthetic package
bytes. They never need an owner signing key.
