#!/usr/bin/env bash
#
# Checks that editing, adding or deleting a data file read by a T4 template
# regenerates exactly the outputs of the templates that read it (see
# Src/TextTemplateInputs.targets), and that all other templates are skipped.
#
# The script edits and touches XML files in the working tree and restores
# their content on exit (their mtimes stay newer). Run it on a tree whose
# projects have been restored (any `dotnet build` does that).
#
# Usage: check-t4-inputs.sh
# Exit code: 0 if every case passes, 1 otherwise.

set -u
cd "$(dirname "$0")/.." || exit 1
ILGPU=ILGPU/ILGPU.csproj
ILGPUC=ILGPUC/ILGPUC.csproj
MATH=ILGPUC/Static/Intrinsics/Math.xml
PROBE=ILGPUC/Static/Intrinsics/ZzT4InputsProbe.xml
WORK=$(mktemp -d)
FAILED=0
cp "$MATH" "$WORK/Math.xml"

restore() {
    cp -p "$WORK/Math.xml" "$MATH" # older than the outputs: no rebuild
    rm -f "$PROBE"
    rm -rf "$WORK"
}
trap restore EXIT

# Runs the transform of a project the way a build does.
transform() {
    if ! dotnet msbuild "$1" -nologo -v:q -t:TextTemplateTransformOnBuild \
        -p:TargetFramework=net10.0 > "$WORK/msbuild.txt" 2>&1; then
        cat "$WORK/msbuild.txt"
        echo "FAIL: transform of $1 failed"
        exit 1
    fi
}

# Generated outputs written after the marker file, sorted.
regenerated() {
    find ILGPU ILGPUC -name '*.tt' -not -path '*/obj/*' | sort |
        while read -r tt; do
            out="${tt%.tt}.cs"
            if [ "$out" -nt "$WORK/marker" ]; then echo "$out"; fi
        done
}

# check <name> <project> <expected outputs...>: runs the transform after the
# change the caller made and compares the regenerated outputs.
check() {
    name=$1; project=$2; shift 2
    transform "$project"
    actual=$(regenerated | tr '\n' ' ')
    expected=
    if [ $# -gt 0 ]; then expected=$(printf '%s\n' "$@" | sort | tr '\n' ' '); fi
    if [ "$actual" = "$expected" ]; then
        echo "PASS: $name"
    else
        echo "FAIL: $name"
        echo "  expected: ${expected:-<none>}"
        echo "  actual:   ${actual:-<none>}"
        FAILED=1
    fi
}

begin() {
    sleep 1 # coarse file-system timestamps
    touch "$WORK/marker"
    sleep 1
}

INTRINSICS="ILGPUC/Static/IntrinsicGeneration.cs
ILGPUC/Static/IntrinsicImplementations.cs ILGPUC/Static/IntrinsicRemapping.cs"

# Bring both projects up to date first.
transform "$ILGPUC"
transform "$ILGPU"

begin
check "no change (ILGPUC)" "$ILGPUC"
check "no change (ILGPU)" "$ILGPU"

begin
sed -i.bak 's/Target="XMath.CopySign"/Target="XMath.CopySignT4Probe"/' "$MATH"
rm -f "$MATH.bak"
check "edit Intrinsics/Math.xml" "$ILGPUC" $INTRINSICS
if ! grep -q CopySignT4Probe ILGPUC/Static/IntrinsicRemapping.cs; then
    echo "FAIL: IntrinsicRemapping.cs does not contain the edited remap target"
    FAILED=1
fi

begin
cp "$WORK/Math.xml" "$MATH"
check "revert Intrinsics/Math.xml" "$ILGPUC" $INTRINSICS
if grep -q CopySignT4Probe ILGPUC/Static/IntrinsicRemapping.cs; then
    echo "FAIL: IntrinsicRemapping.cs still contains the reverted remap target"
    FAILED=1
fi

begin
touch ILGPUC/Static/Values.xml
check "touch Values.xml" "$ILGPUC" ILGPUC/Static/ValueKinds.cs

begin
touch ILGPUC/Static/BinaryMathOperations.xml
check "touch BinaryMathOperations.xml" "$ILGPUC" ILGPUC/Static/ValueKinds.cs \
    ILGPUC/IR/PureValues/Construction/ArithmeticOperations.cs

# Added and deleted files are detected even when they are older than the
# outputs.
begin
sed 's/Type Name="Activator"/Type Name="ZzT4InputsProbe"/' \
    ILGPUC/Static/Intrinsics/Activator.xml > "$PROBE"
touch -t 200001010000 "$PROBE"
check "add an Intrinsics/*.xml file" "$ILGPUC" $INTRINSICS

begin
rm -f "$PROBE"
check "delete an Intrinsics/*.xml file" "$ILGPUC" $INTRINSICS

begin
touch ILGPU/Static/CudaVersions.xml
check "touch CudaVersions.xml" "$ILGPU" \
    ILGPU/Runtime/Cuda/CudaArchitecture.Generated.cs \
    ILGPU/Runtime/Cuda/CudaDriverVersion.Generated.cs \
    ILGPU/Runtime/Cuda/CudaInstructionSet.Generated.cs

begin
touch ILGPU/Runtime/OpenCL/CLAPI.xml
check "touch OpenCL/CLAPI.xml" "$ILGPU" ILGPU/Static/DllImports.cs

begin
touch ILGPU/Runtime/Cuda/Libraries/API/CuRandAPI.xml
check "touch CuRandAPI.xml" "$ILGPU" \
    ILGPU/Runtime/Cuda/Libraries/API/CuRandNativeMethods.cs

begin
check "no change afterwards (ILGPUC)" "$ILGPUC"
check "no change afterwards (ILGPU)" "$ILGPU"

if [ "$FAILED" = 0 ]; then
    echo "All T4 input checks passed."
else
    echo "T4 input checks failed: declare every data file a template reads as a"
    echo "TextTemplateInput of that template (see Src/TextTemplateInputs.targets)."
fi
exit "$FAILED"
