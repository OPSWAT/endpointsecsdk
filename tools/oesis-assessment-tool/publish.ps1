# Builds the copy of the tool that people download, into bin\.
#   powershell -ExecutionPolicy Bypass -File publish.ps1
# It differs from a plain release build in two ways: it needs no Visual C++ runtime on the
# machine it runs on, and it holds no file paths (and so no user name) from this machine.
# Only the program goes in bin. This repository is public: never put the SDK libraries,
# license.cfg, pass_key.txt or download_token.txt there.
$ErrorActionPreference = 'Stop'
$here = $PSScriptRoot
$cargo = if ($env:CARGO_HOME) { $env:CARGO_HOME } else { "$env:USERPROFILE\.cargo" }
$flags = @('-Ctarget-feature=+crt-static', '-Clink-arg=/PDBALTPATH:%_PDB%', "--remap-path-prefix=$env:USERPROFILE=~", "--remap-path-prefix=$cargo=cargo", "--remap-path-prefix=$here=.")
$env:CARGO_ENCODED_RUSTFLAGS = $flags -join [char]0x1f
$ErrorActionPreference = 'Continue'
cargo build --release --locked --manifest-path "$here\Cargo.toml" --target-dir "$here\target\publish"
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
$exe = "$here\target\publish\release\oesis-assessment-tool.exe"
$text = [Text.Encoding]::GetEncoding(28591).GetString([IO.File]::ReadAllBytes($exe))
foreach ($word in "Users\$env:USERNAME", "Users/$env:USERNAME") {
  if ($text.IndexOf($word, [StringComparison]::OrdinalIgnoreCase) -ge 0) { Write-Output "Not published: the program still holds a path with this machine's user name."; exit 1 }
}
[void](New-Item -ItemType Directory -Force "$here\bin")
Copy-Item $exe "$here\bin\" -Force
"Published bin\oesis-assessment-tool.exe, $([math]::Round((Get-Item $exe).Length/1MB,1)) MB"
