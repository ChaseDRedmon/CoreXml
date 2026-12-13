#!/usr/bin/env bash
# Print just the two method bodies used in the storage comparison.
set -euo pipefail
bin=$(cd "${1:?Path to CheckName outputs}" && pwd)
dll=System.Text.Xml.Healthcare.Contracts.dll
(cd "$bin" && sha256sum --quiet -c receipt)
cmp "$bin/10/$dll" "$bin/11/$dll"
(cd "$bin/10" && sha256sum "$dll")
ilspycmd --disable-updatecheck -il "$bin/10/$dll" |
  awk '/^[[:space:]]*\.method / { body="" }
       /^[[:space:]]*IL_/ { sub(/^[[:space:]]*/, ""); body=body $0 "\n" }
       /end of method XcpdPersonName::(set_Parts|\.ctor)$/ { print $NF; printf "%s",body; count++ }
       END { if (count != 2) exit 1 }'
