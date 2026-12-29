#!/bin/sh
# `hermitcrab exclude` against the real Time Machine and Spotlight, on a macOS VM (it changes Spotlight's privacy list,
# though only for a folder it makes, and takes it off again). As an ordinary user, no sudo:
#   both kinds go on, are seen by tmutil and by a search that stops finding the folder's files, and come off again;
#   a folder inside an excluded one, a link to it, a folder that isn't there and a wrong call exit as documented.
# Spotlight must be indexing the disk (`mdutil -s /System/Volumes/Data`; a VM image may have it off, and
# `sudo mdutil -i on /System/Volumes/Data` turns it on), or the searches prove nothing and the script stops at the first.
# Usage: mac-exclusions.sh HERMITCRAB   (HERMITCRAB: the binary, published for this Mac)
set -u
crab="$1"
top="$HOME/hc-exclude-$$"
word="hcexclude$$"
mkdir -p "$top/Work/sub" "$top/Other" "$top/Work/-dash"
ln -s Work "$top/link"
echo "$word" > "$top/Work/$word-work.txt"
echo "$word" > "$top/Other/$word-other.txt"
failed=0

cleanup() {
  "$crab" exclude remove "$top/Work" >/dev/null 2>&1
  rm -rf "$top"
}
trap cleanup EXIT

exits() { # exits CODE WHAT ARGS...
  want="$1"; what="$2"; shift 2
  said="$("$crab" exclude "$@" 2>&1)"; got=$?
  if [ "$got" = "$want" ]; then echo "PASS $what (exit $got): $said"; else echo "FAIL $what: exit $got, not $want: $said"; failed=1; fi
}

# finds COUNT WHAT: Spotlight finds that many of the two files within 60 seconds. mdfind can hang, so each has 5.
finds() {
  tries=0
  while :; do
    n="$(perl -e 'alarm 5; exec @ARGV' mdfind "kMDItemFSName == '$word*'" 2>/dev/null | wc -l | tr -d ' ')"
    [ "$n" = "$1" ] && { echo "PASS $2: Spotlight finds $n"; return; }
    tries=$((tries + 1))
    [ "$tries" -ge 30 ] && { echo "FAIL $2: Spotlight finds $n, not $1"; failed=1; return; }
    sleep 2
  done
}

finds 2 "before"
[ "$failed" = 0 ] || { mdutil -s /System/Volumes/Data; exit 1; }
exits 1 "check before" check "$top/Work"
exits 0 "add" add "$top/Work"
exits 0 "check after" check "$top/Work"
exits 0 "a folder inside it" check "$top/Work/sub"
exits 0 "a link to it" check "$top/link"
cd "$top/Work" && exits 0 "a folder named with a dash, after --" check -- -dash
exits 2 "the same without --" check -dash
cd "$HOME"
exits 1 "the folder beside it" check "$top/Other"
exits 0 "add again" add "$top/Work"
tmutil isexcluded "$top/Work" | grep -q '^\[Excluded\]' && echo "PASS tmutil agrees" || { echo "FAIL tmutil doesn't agree"; failed=1; }
listed() { # listed COUNT WHAT FLAG PATH: on that list or not, within 60 seconds, as Spotlight takes a while to see a mark
  tries=0
  while :; do
    n="$("$crab" exclude list "$3" 2>/dev/null | grep -cxF "$4")"
    [ "$n" = "$1" ] && { echo "PASS $2"; return; }
    tries=$((tries + 1))
    [ "$tries" -ge 30 ] && { echo "FAIL $2: listed $n times, not $1"; failed=1; return; }
    sleep 2
  done
}
listed 1 "on the search list" --search "$top/Work"
listed 1 "on the backup list, though Spotlight can't find it" --backup "$top/Work"
exits 0 "a folder kept out of backups only" add --backup "$top/Other"
listed 1 "on the backup list" --backup "$top/Other"
listed 0 "not on the search list" --search "$top/Other"
exits 0 "back in backups" remove --backup "$top/Other"
listed 0 "off the backup list" --backup "$top/Other"
finds 1 "excluded"
exits 1 "remove from the folder inside it" remove "$top/Work/sub"
exits 0 "remove only from search" remove --search "$top/Work"
exits 0 "backup is still excluded" check --backup "$top/Work"
exits 1 "search isn't" check --search "$top/Work"
exits 0 "remove" remove "$top/Work"
exits 1 "check after remove" check "$top/Work"
finds 2 "removed"
exits 1 "a folder that isn't there" add "$top/nope"
exits 2 "a wrong call" add
exits 2 "a wrong flag" check --serach "$top/Work"
exit "$failed"
