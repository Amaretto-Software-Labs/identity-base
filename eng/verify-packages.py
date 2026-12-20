"""Inspect the built release archives and install them into clean, temporary consumers."""

import base64
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import tarfile
import tempfile
import xml.etree.ElementTree as ET
import zipfile


NUGET = ["Identity.Base" + suffix for suffix in (
    "", ".Roles", ".Admin", ".Organizations", ".ServicePrincipals", ".AspNet", ".Email.MailJet", ".Email.SendGrid",
)]
NPM = ["client-core", "react-client", "react-organizations", "angular-client", "angular-organizations"]


def require(condition, message):
    if not condition:
        raise ValueError(message)


def verify_nuget(folder, version, consumer):
    normalized = version.split("+")[0]
    references = []
    hashes = {}
    for name in NUGET:
        package = folder / f"{name}.{normalized}.nupkg"
        with zipfile.ZipFile(package) as archive:
            spec = ET.fromstring(archive.read(f"{name}.nuspec")).find("{*}metadata")
            require(spec.findtext("{*}id") == name, f"Unexpected package ID in {package}")
            require(spec.findtext("{*}version").split("+")[0] == normalized, f"Unexpected version in {package}")
            require(f"lib/net10.0/{name}.dll" in archive.namelist(), f"Missing .NET 10 assembly in {package}")
            for dep in spec.iterfind(".//{*}dependency"):
                if dep.get("id") in NUGET:
                    require(dep.get("version") == normalized, f"{name} has a mismatched reference to {dep.attrib}")
        references.append(f'<PackageReference Include="{name}" Version="[{normalized}]" />')
        hashes[f"{name}/{normalized}"] = base64.b64encode(hashlib.sha512(package.read_bytes()).digest()).decode()

    (consumer / "Consumer.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework>'
        '<OutputType>Library</OutputType></PropertyGroup><ItemGroup>' + "".join(references) + '</ItemGroup></Project>')
    (consumer / "Passkeys.cs").write_text(
        'using Identity.Base.Options; using Identity.Base.Features.Authentication.Passkeys; '
        'public record Settings(PasskeyOptions Options, IPasskeyChallengeStore Store);')
    subprocess.run(["dotnet", "restore", "--source", folder, "--source", "https://api.nuget.org/v3/index.json",
                    "--packages", consumer / "packages"], cwd=consumer, check=True)
    assets = json.loads((consumer / "obj/project.assets.json").read_text())
    for key, digest in hashes.items():
        require(assets["libraries"][key]["sha512"] == digest, f"Expected the local candidate for {key}")
    subprocess.run(["dotnet", "build", "--no-restore", "-c", "Release"], cwd=consumer, check=True)


def verify_npm(folder, version, consumer):
    archives = []
    for name in NPM:
        package = folder / f"identity-base-{name}-{version}.tgz"
        archives.append(package)
        with tarfile.open(package, "r:gz") as archive:
            files = archive.getnames()
            for path in ["package/package.json", "package/dist/package.json"]:
                if path not in files and path.startswith("package/dist/"):
                    continue
                manifest = json.load(archive.extractfile(path))
                require(manifest["name"] == f"@identity-base/{name}", f"Wrong name in {package}")
                require(manifest["version"] == version, f"Wrong version in {package}")
                for group in ("dependencies", "peerDependencies"):
                    for dep, value in manifest.get(group, {}).items():
                        if dep.startswith("@identity-base/"):
                            require(value == version, f"{name} has a mismatched {dep} dependency ({value})")
                if path == "package/package.json":
                    for entry in ("main", "module", "types"):
                        require("package/" + manifest[entry] in files, f"Missing {entry} entry in {package}")

    lock = json.loads(Path("packages/identity-angular-client/package-lock.json").read_text())["packages"]
    angular = ["@angular/" + name for name in ("common", "core", "compiler", "platform-browser", "router")]
    peers = [f"{name}@{lock['node_modules/' + name]['version']}" for name in angular]
    (consumer / "package.json").write_text('{"private":true,"type":"module"}')
    subprocess.run(["npm", "install", "--no-audit", "--no-fund", "--ignore-scripts", *archives, *peers,
                    "react@19", "react-dom@19", "@types/react@19", "rxjs@7"], cwd=consumer, check=True)
    (consumer / "check.ts").write_text("""
import '@angular/compiler'
import { IdentityAuthManager, isPasskeySupported } from '@identity-base/client-core'
import { usePasskeys, usePasskeyLogin } from '@identity-base/react-client'
import { OrganizationsProvider } from '@identity-base/react-organizations'
import { IdentityPasskeyService } from '@identity-base/angular-client'
import { OrganizationsService } from '@identity-base/angular-organizations'
for (const item of [IdentityAuthManager, isPasskeySupported, usePasskeys, usePasskeyLogin,
  OrganizationsProvider, IdentityPasskeyService, OrganizationsService]) {
  if (typeof item !== 'function') throw new Error('Missing SDK export')
}
""")
    tsc = Path("packages/identity-client-core/node_modules/typescript/bin/tsc").resolve()
    subprocess.run(["node", tsc, "--module", "ESNext", "--moduleResolution", "Bundler", "--target", "ES2022",
                    "--strict", "--outDir", "compiled", "check.ts"], cwd=consumer, check=True)
    subprocess.run(["node", "compiled/check.js"], cwd=consumer, check=True)


if __name__ == "__main__":
    release, output = sys.argv[1:]
    with tempfile.TemporaryDirectory() as temporary:
        root = Path(temporary)
        for platform, verify in [("nuget", verify_nuget), ("npm", verify_npm)]:
            (root / platform).mkdir()
            verify(Path(output).resolve(), release, root / platform)
    print(f"Verified eight NuGet packages and five npm packages for {release}.")
