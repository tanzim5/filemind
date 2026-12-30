param([string]$Source)
$ErrorActionPreference = "Stop"
$rev = "c2e03f26442ab2e4b9e14c3919a85eede2f86d84"
$repo = Split-Path $PSScriptRoot
$out = Join-Path $repo 'native\FileMind.WinUI\TinyASR'
if (!$Source) {
    $Source = Join-Path $repo "build\tinyasr-$rev"
    if (!(Test-Path "$Source\.git")) {
        git clone --no-checkout --filter=blob:none https://github.com/dkaraush/tinyasr.git $Source
        if ($LASTEXITCODE) { throw 'TinyASR clone failed' }
        git -C $Source sparse-checkout set src include
        if ($LASTEXITCODE) { throw 'Sparse checkout failed' }
        git -C $Source checkout --detach $rev
        if ($LASTEXITCODE) { throw 'TinyASR checkout failed' }
    }
}
if ((git -C $Source rev-parse HEAD) -ne $rev -or (git -C $Source status --porcelain -- src include Cargo.toml build.rs)) { throw 'Unexpected TinyASR source' }
Push-Location $Source
try {
    cargo rustc --release --offline --features c-api --lib --crate-type cdylib
    if ($LASTEXITCODE) { throw 'TinyASR build failed' }
    Copy-Item target\release\tinyasr.dll $out -Force
} finally { Pop-Location }
$hashes = Get-Content "$repo\app\tiny_asr.py" -Raw
foreach ($name in @("bn.tzf.gz","en-es-it-pt.tzf.gz","silero_vad.onnx.gz")) {
    if ($hashes -notmatch ('"' + [regex]::Escape($name) + '": "([a-f0-9]{64})"')) { throw "Missing checksum for $name" }
    $expected = $Matches[1]
    $file = Join-Path $out $name
    if (!(Test-Path $file)) {
        Invoke-WebRequest "https://raw.githubusercontent.com/dkaraush/tinyasr/$rev/models/$name" -OutFile "$file.part"
        if ((Get-FileHash "$file.part").Hash -ne $expected) { throw "Invalid download for $name" }
        Move-Item "$file.part" $file
    }
    if ((Get-FileHash $file).Hash -ne $expected) { throw "Invalid pack $name" }
}
