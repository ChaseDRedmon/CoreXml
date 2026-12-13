#!/usr/bin/env bash
# Linux, Python with lxml and an isolated prepopulated validator home.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
standards=$(realpath "${1:?Standards folder}")
wire=$(realpath "${2:?Folder with captured XML}")
jar=$(realpath "${3:?HL7 validator_cli.jar}")
home=$(realpath "${4:?Isolated validator home}")
out=$(realpath -m "${5:?Fresh output folder}")
py=${PYTHON:-python3}
"$py" -I -B "$here/prepare.py" "$standards" "$wire" "$jar" "$home" "$out"
cd "$out"
"$py" -I -B "$here/verify.py" "$standards" "$wire" >wire.csv
sha256sum input/*.xml participants/*.xml endpoints/*.xml guide/*.json > inputs.sha256
for batch in input participants endpoints; do
    args=()
    case "$batch" in
        participants) args=(-profile "https://sequoiaproject.org/fhir/rce/StructureDefinition/Participant");;
        endpoints) args=(-profile "https://sequoiaproject.org/fhir/rce/StructureDefinition/RCE-Endpoint");;
    esac
    echo "Checking $batch"
    timeout 720 unshare --user --map-current-user --net java "-Duser.home=$home" -XX:ActiveProcessorCount=3 -Xmx3g \
        -jar "$jar" "$out/$batch" -version 4.0.1 -tx n/a -ig "$out/guide" "${args[@]}" -output "$out/$batch.json" \
        >"$batch.log" 2>&1 || { tail -15 "$batch.log"; exit 1; }
done
sha256sum --quiet --check inputs.sha256
"$py" -I -B "$here/check.py" "$out" >issues.csv
echo "HL7 validation complete"
