# Installs the newest HermitCrab preview build on Windows (Windows PowerShell 5.1 or PowerShell 7):
#
#   irm https://hermitcrab.sh/preview.ps1 | iex
#
# The short form of `& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Preview`, which is all it
# runs: install.ps1 with -Preview, from the scope iex runs this in. It sets no variables, never calls `exit`, so the
# window stays open, and leaves $LASTEXITCODE as install.ps1 leaves it.
& ([scriptblock]::Create((irm https://hermitcrab.sh/install.ps1))) -Preview
