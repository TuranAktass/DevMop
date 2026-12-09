# Training and local review

Build on Windows with the SDK pinned in `global.json`.

```powershell
dotnet build DevMop.sln
dotnet build tools/DevMop.Training/DevMop.Training.csproj
./datasets/fixtures/Invoke-DiscoveryExperiment.ps1 `
  -Cli ./src/DevMop.Cli/bin/Debug/net10.0/DevMop.Cli.exe `
  -Trainer ./tools/DevMop.Training/bin/Debug/net10.0/DevMop.Training.exe `
  -OutputDirectory ./artifacts/experiment
```

To review new examples, export `devmop scan --root PATH --dataset examples.devmop-dataset.jsonl --review-index examples.devmop-review.jsonl`. Write one label object per line with `sampleId`, `label`, and `provenance`. For reviewed real data, `provenance` is `humanVerified`. Run `DevMop.Training label DATASET LABELS OUTPUT`, then `DevMop.Training train TRAIN_DATASET HOLDOUT_DATASET NEW_OUTPUT_DIRECTORY`. The tool checks schema, provenance and partition overlap. Use a new output directory to compare versions.

Run `devmop scan --root PATH --model folder-model.json --diagnostics` or enter the model path on Desktop. Disable suggestions by omitting or clearing the model path. Use a new verified model file and point the next scan at it. Keep review maps, local datasets, models and reports in `artifacts`, `datasets/local`, or `models/local`.
