$ErrorActionPreference = "Stop"
$target = Join-Path $PSScriptRoot "..\models\clip"
New-Item -ItemType Directory -Force $target | Out-Null
$base = "https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/main"
foreach ($file in "onnx/vision_model_quantized.onnx", "onnx/text_model_quantized.onnx", "vocab.json", "merges.txt") {
    $out = Join-Path $target (Split-Path $file -Leaf)
    if (-not (Test-Path $out)) {
        Write-Host "Downloading $file"
        Invoke-WebRequest -UseBasicParsing "$base/$file" -OutFile $out
    }
}
Write-Host "CLIP models ready in $((Resolve-Path $target).Path)"
