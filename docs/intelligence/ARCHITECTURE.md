# Intelligence architecture

Deterministic discovery runs first. Optional feature extraction reads the same inventory and feeds `IFolderSuggestionEngine`. The Infrastructure linear scorer applies a top-score and margin cutoff. Suggestions carry baseline, proposed class and score. Abstention has an empty prediction. An incompatible, missing or corrupt model leaves the deterministic scan in service. Scores remain uncalibrated.

Verified graph relationships alone join automatic groups. The experimental relationship port accepts numeric features for the nearest ambiguous ancestor within four levels and a separate threshold. It reports a proposed edge and leaves the deterministic graph intact. No trained relationship model ships. Folder scores never produce edges or cleanup proposals.

The training console runs ML.NET 5.0.0 on CPU with SDCA maximum entropy, one-vs-all FastForest and LightGBM. The product runtime reads a small data-only logistic package using existing .NET libraries. Domain has no model or training dependency. Models and datasets are local files, with no automatic download, upload, or retraining.
