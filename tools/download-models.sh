#!/bin/sh
set -eu

target="$(cd "$(dirname "$0")/.." && pwd)/models/clip"
base="https://huggingface.co/Xenova/clip-vit-base-patch32/resolve/main"
mkdir -p "$target"
for file in onnx/vision_model_quantized.onnx onnx/text_model_quantized.onnx vocab.json merges.txt; do
    out="$target/$(basename "$file")"
    if [ ! -f "$out" ]; then
        echo "Downloading $file"
        curl -fL "$base/$file" -o "$out.part"
        mv "$out.part" "$out"
    fi
done
echo "CLIP models ready in $target"
