#!/usr/bin/env bash
source "$(dirname "$0")/common.sh"
fixture=$(cd "${1:?Directory fixture root with net10.0 Release binaries}" && pwd)
alt=$(cd "${2:?Retargeted Directory root with net11.0 Release binaries}" && pwd)
binding=$(cd "${3:?PR 635 checkout with Release binaries}" && pwd)
after=$(cd "${4:?New checkout with Release binaries}" && pwd)
mkdir "${5:?New output directory}"
out=$(cd "$5" && pwd)
(cd "$here";sha256sum -c --quiet probe.sha256)
mkdir "$out"/{before,binding,after}
cp -a "$here/Probe" "$here/Trace" "$out/"
cd "$out"
for tree in "$fixture" "$binding" "$after";do
    test -z "$(git -C "$tree" status --porcelain)"
done
git -C "$binding" rev-parse HEAD > binding.sha
git -C "$after" rev-parse HEAD > after.sha
echo '885657763fef1bd4b7a18862fa36d26d0f3d9e45' > before.sha
test "$(cat binding.sha)" = '41220499dc39180fa5a1416496dbc869c197215a'
git -C "$after" merge-base --is-ancestor "$(cat binding.sha)" HEAD
git -C "$fixture" diff --quiet "$(cat before.sha)" HEAD -- src benchmarks Directory.Build.props Directory.Build.targets
git -C "$fixture" diff --quiet f11b2b47c57c547773fb96b993651ffe81dc36b8 "$(cat before.sha)" -- src/System.Text.Xml
app=System.Text.Xml.IntegrationBenchmarks
core=System.Text.Xml.dll
for n in 10 11;do
    tfm=net$n.0
    src=$fixture
    if [[ $n = 11 ]];then src=$alt;fi
    cp -a "$src/benchmarks/$app/bin/Release/$tfm" "before/$tfm"
    if [[ -f before/$tfm/System.Text.Xml.pdb ]];then mv "before/$tfm/System.Text.Xml.pdb" "$tfm-saved.pdb";fi
    for mode in before binding after;do
        if [[ $mode != before ]];then
            cp -a "before/$tfm" "$mode/$tfm"
            cp "${!mode}/src/System.Text.Xml/bin/Release/$tfm/$core" "$mode/$tfm/"
        fi
        (cd "$mode/$tfm" && find . -name '*.dll' -type f -print0 | sort -z | xargs -0 sha256sum) > "$mode/$tfm.sha256"
        diff <(grep -Fv "  ./$core" "before/$tfm.sha256") <(grep -Fv "  ./$core" "$mode/$tfm.sha256")
    done
    test "$(sha256sum {before,binding,after}/$tfm/$core |cut -d' ' -f1 |sort -u |wc -l)" -eq 3
done
run compile-probe dotnet build Probe -c Release -p:Binaries="$out/before"
run compile-trace dotnet build Trace -c Release
for n in 10 11;do
    tfm=net$n.0
    for mode in before binding after;do
        cp -a "Probe/bin/Release/$tfm" "$mode/probe-$tfm"
        cmp "before/$tfm/$core" "$mode/probe-$tfm/$core"
        cp "$mode/$tfm/$core" "$mode/probe-$tfm/"
        cmp "$mode/$tfm/System.Text.Xml.Healthcare.Contracts.dll" "$mode/probe-$tfm/System.Text.Xml.Healthcare.Contracts.dll"
        (cd "$mode/probe-$tfm" && sha256sum *.dll) > "$mode/probe-$tfm.sha256"
        diff <(grep -Fv "  $core" "before/probe-$tfm.sha256") <(grep -Fv "  $core" "$mode/probe-$tfm.sha256")
    done
done
sha256sum --check --quiet "$here/probe.sha256"
dotnet --info >runtime.info
dotnet-trace --version >trace.version
date -Is >complete
