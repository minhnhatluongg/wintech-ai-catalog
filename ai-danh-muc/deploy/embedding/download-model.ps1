# Tải model BGE-M3 (bản ONNX cho TEI CPU) về ./models/bge-m3 — dùng cho service bge-m3-local.
# Chạy: powershell -ExecutionPolicy Bypass -File deploy/embedding/download-model.ps1
$ErrorActionPreference = "Stop"
$dir = Join-Path $PSScriptRoot "models\bge-m3"
$base = "https://huggingface.co/BAAI/bge-m3/resolve/main"
New-Item -ItemType Directory -Force (Join-Path $dir "onnx"), (Join-Path $dir "1_Pooling") | Out-Null
$files = "config.json", "tokenizer.json", "tokenizer_config.json", "special_tokens_map.json", "sentence_bert_config.json",
         "config_sentence_transformers.json", "1_Pooling/config.json", "onnx/model.onnx", "onnx/model.onnx_data"
foreach ($f in $files) {
    $out = Join-Path $dir $f.Replace('/', '\')
    Write-Host "Tải $f ..."
    curl.exe -L --fail -C - -o $out "$base/$f"      # -C - : tải tiếp nếu bị ngắt
    if ($LASTEXITCODE -ne 0) { throw "Tải $f lỗi (exit $LASTEXITCODE)" }
}
$expected = "1eebfb28493f67bba03ce0ef64bfdc7fc5a3bd9d7493f818bb1d78cd798416b4"
$actual = (Get-FileHash (Join-Path $dir "onnx\model.onnx_data") -Algorithm SHA256).Hash.ToLower()
if ($actual -ne $expected) { throw "model.onnx_data sai SHA-256 ($actual) — xóa file và tải lại." }
Write-Host "Xong: $dir (SHA-256 model.onnx_data hợp lệ)."
