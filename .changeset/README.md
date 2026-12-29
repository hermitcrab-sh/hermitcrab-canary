# Changesets

Record a user-facing change in the same PR that makes it:

```bash
shiprig add -p HermitCrab --bump patch -m "A short paragraph for the person reading the changelog."
```

`shiprig release` on `main` turns the pending changesets into a version bump and `CHANGELOG.md`, tags
`v<version>`, and pushes, and the tag is what publishes (docs/releasing.md). Don't hand-edit the version or the
changelog.
