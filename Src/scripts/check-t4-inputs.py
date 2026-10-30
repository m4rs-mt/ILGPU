#!/usr/bin/env python3
#
# Static part of check-t4-inputs.sh: checks the TextTemplateInput declarations
# (see Src/TextTemplateInputs.targets) of ILGPU and ILGPUC against the T4
# templates and data files in the tree, and writes the cases that the shell
# script runs to check that touching a declared input regenerates exactly the
# outputs of the templates that declare it.
#
# Checks:
#  - every declared input and template exists;
#  - every XML file in the projects is declared as the input of a template,
#    except the files in NOT_TEMPLATE_INPUTS;
#  - every XML file name that a template names in a string literal is the name
#    of an input of that template, and so is every one that an include file of
#    the template names in a member that the template calls;
#  - a template that lists the XML files of a directory (Directory.GetFiles
#    with "*.xml"), itself or through such a member, declares all XML files of
#    a directory as inputs.
#
# Usage: check-t4-inputs.py <cases file>, run from Src/.
# Writes one case per line to the cases file: the project, an input and the
# outputs of the templates that declare it, separated by tabs. Inputs that the
# same templates declare share one case, with the first input of their
# directory; the existence check above covers the others.
# Exit code: 0 if every check passes, 1 otherwise.

import functools
import json
import os
import re
import subprocess
import sys

PROJECTS = ["ILGPU", "ILGPUC"]

# XML files in the projects that no template reads.
NOT_TEMPLATE_INPUTS = {
    "ILGPUC/Static/BackendMappings/PTX.xml",
}

INCLUDE = re.compile(r'<#@\s*include\s+file="([^"]+)"')
XML_LITERAL = re.compile(r'"([^"*]*\.xml)"')
XML_GLOB = re.compile(r'GetFiles\([^)]*"\*\.xml"')
CLASS_OR_BRACE = re.compile(r"\bclass\s+(\w+)|[{}]")
MEMBER = re.compile(
    r"^[ \t]*((?:[\w.<>\[\],?]+[ \t]+)+)(\w+)[ \t]*(?:<[^>()]*>)?\(",
    re.MULTILINE)
NOT_A_TYPE = {"new", "return", "await", "throw", "in", "else", "case", "var"}


def rel(path):
    """Returns the given path relative to Src/, with forward slashes."""
    return os.path.relpath(os.path.normpath(path)).replace(os.sep, "/")


@functools.cache
def target_framework():
    """Returns the target framework that the projects take from Directory.Build.props."""
    output = subprocess.run(
        ["dotnet", "msbuild", "ILGPU/ILGPU.csproj", "-nologo",
         "-getProperty:LibraryLatestTargetFramework"],
        capture_output=True, text=True)
    if output.returncode != 0 or not output.stdout.strip():
        print(output.stdout + output.stderr)
        sys.exit("FAIL: reading the target framework failed")
    return output.stdout.strip()


def declared_inputs(project):
    """Returns the (input, template) pairs that the project declares."""
    csproj = f"{project}/{project}.csproj"
    output = subprocess.run(
        ["dotnet", "msbuild", csproj, "-nologo",
         "-getItem:TextTemplateInput", f"-p:TargetFramework={target_framework()}"],
        capture_output=True, text=True)
    if output.returncode != 0:
        print(output.stdout + output.stderr)
        sys.exit(f"FAIL: evaluating {csproj} failed")
    if not output.stdout.strip():
        return []
    items = json.loads(output.stdout)["Items"].get("TextTemplateInput", [])
    return [
        (rel(item["FullPath"]),
         rel(os.path.join(project, item["Template"].replace("\\", "/"))))
        for item in items
    ]


def template_files(path, files):
    """Adds the text of a template file and of the files it includes."""
    if path in files or not os.path.isfile(path):
        return files
    with open(path, encoding="utf-8-sig") as file:
        files[path] = file.read()
    for include in INCLUDE.findall(files[path]):
        template_files(rel(os.path.join(os.path.dirname(path), include)), files)
    return files


def enclosing_member(text, position):
    """Returns the class and the member that contain the given position of an
    include file; the class is None for a member outside of classes."""
    classes, pending = [], None
    for match in CLASS_OR_BRACE.finditer(text, 0, position):
        if match.group(1):
            pending = match.group(1)
        elif match.group(0) == "{":
            classes.append(pending)
            pending = None
        elif classes:
            classes.pop()
    members = [
        match.group(2) for match in MEMBER.finditer(text, 0, position)
        if match.group(1).split()[-1] not in NOT_A_TYPE
    ]
    owner = next((name for name in reversed(classes) if name), None)
    return owner, members[-1] if members else None


def is_called(owner, member, texts):
    """Returns true if the given texts call the given member."""
    if member is None:
        return True
    if owner is not None:
        call = re.compile(rf"\b{owner}\.{member}\s*\(")
        return any(call.search(text) for text in texts)
    # Its declaration and at least one call
    call = re.compile(rf"\b{member}\s*\(")
    return sum(len(call.findall(text)) for text in texts) > 1


def read_files(template):
    """Returns the XML files that a template reads: the names in string
    literals, and "*.xml" for all XML files of a directory."""
    files = template_files(template, {})
    names = set()
    for path, text in files.items():
        found = [(m.start(), os.path.basename(m.group(1)))
                 for m in XML_LITERAL.finditer(text)]
        found += [(m.start(), "*.xml") for m in XML_GLOB.finditer(text)]
        for position, name in found:
            if path == template or is_called(
                    *enclosing_member(text, position), files.values()):
                names.add(name)
    return names


def project_files(extension):
    """Returns the files of the projects with the given extension."""
    for project in PROJECTS:
        for root, dirs, files in os.walk(project):
            dirs[:] = sorted(d for d in dirs if d not in ("obj", "bin"))
            for name in sorted(files):
                if name.endswith(extension):
                    yield rel(os.path.join(root, name))


def main():
    failures = []
    pairs = {project: declared_inputs(project) for project in PROJECTS}
    inputs_of = {}
    for project, project_pairs in pairs.items():
        for input, template in project_pairs:
            inputs_of.setdefault(template, set()).add(input)
            if not os.path.isfile(input):
                failures.append(f"{template}: declared input {input} does not exist")
        for template in {template for _, template in project_pairs}:
            if not template.endswith(".tt") or not os.path.isfile(template):
                failures.append(f"declared template {template} does not exist")

    declared = set().union(*inputs_of.values()) if inputs_of else set()
    xml_files = set(project_files(".xml"))
    for xml in sorted(xml_files - declared - NOT_TEMPLATE_INPUTS):
        failures.append(f"{xml} is not declared as the input of a template")

    for template in project_files(".tt"):
        read = read_files(template)
        inputs = inputs_of.get(template, set())
        names = {os.path.basename(input) for input in inputs}
        for name in sorted(read - names - {"*.xml"}):
            failures.append(f"{template} reads {name}, which it does not declare")
        if "*.xml" in read:
            directories = {os.path.dirname(input) for input in inputs}
            if not any(
                {xml for xml in xml_files if os.path.dirname(xml) == directory}
                <= inputs
                for directory in directories
            ):
                failures.append(
                    f"{template} reads all XML files of a directory, but does "
                    "not declare all XML files of one as inputs")

    with open(sys.argv[1], "w", encoding="utf-8") as cases:
        for project, project_pairs in pairs.items():
            templates_of = {}
            for input, template in project_pairs:
                templates_of.setdefault(input, set()).add(template)
            groups = {}
            for input, templates in templates_of.items():
                key = (os.path.dirname(input), frozenset(templates))
                groups.setdefault(key, []).append(input)
            for (_, templates), group in sorted(
                    groups.items(), key=lambda entry: min(entry[1])):
                outputs = sorted(t[:-len(".tt")] + ".cs" for t in templates)
                cases.write(
                    f"{project}/{project}.csproj\t{min(group)}\t"
                    f"{' '.join(outputs)}\n")

    for failure in failures:
        print(f"FAIL: {failure}")
    if not failures:
        print("PASS: TextTemplateInput declarations match the templates")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
