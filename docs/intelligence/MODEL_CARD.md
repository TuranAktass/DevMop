# Model card

The experimental model is a CPU-only multinomial logistic scorer exported from ML.NET 5.0.0 SDCA. Feature schema and dataset version are both 1. Training uses seed 24601, 100 iterations, and single-threaded trainers. The package contains model version, algorithm, training settings, limitations, holdout metrics, classes, weights, thresholds and a SHA-256 checksum over the exact payload. Loading validates the checksum, schema, bounded file size, class membership and weight dimensions.

Model output is evaluated at a top score of 0.70 with a 0.15 margin. The package supports only the classes present in training. The current sample is synthetic and unevenly distributed. Close scores cause abstention. Scores are unsuitable for asserting correctness or authorizing any action. No model is enabled or bundled for ordinary scans.

See [evaluation](EVALUATION_REPORT.md) and [performance](PERFORMANCE_REPORT.md) for executed evidence.
