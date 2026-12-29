---
"HermitCrab": patch
---

The Spec tab now lists the fleet files, as the Status screen's Repo pane does: a Machines group at the end of `[1] Files` holds every `fleet/<host>.yaml` in the spec repo, this machine's marked as applying here and the others muted. Choosing one shows its text. HermitCrab writes these files after each check, so `e` doesn't open them in an editor, they never get the `+` or `~` mark (the save step leaves them out), and the profile filter shows them only on "all". The Repo pane on the Status screen now names this machine's fleet file as it is written, in lower case (`fleet/build-box.yaml` rather than `fleet/BUILD-BOX.yaml`).
