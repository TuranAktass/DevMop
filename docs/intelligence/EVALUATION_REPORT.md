# Discovery v2 intelligence evaluation

The initial executed fixture experiment contained 83 exported folder samples. Training used 50 fixture-expectation labels across five groups and holdout used 29 across six groups. Four samples were unlabeled. No human-verified real-world labels were available. Fixture groups were held together and the holdout used different ecosystem/layout families. The benchmark variants remain synthetic, with limited independent variation. Treat these results as comparison and regression evidence for the supplied cases.

| Method | Accuracy | Macro F1 | Project FP / FN | Abstention | Generated vs other |
| --- | ---: | ---: | ---: | ---: | ---: |
| Legacy marker rule, project decision | 48.3% | n/a | 15 / 0 | n/a | n/a |
| Deterministic v2 | 100% | 1.000 | 0 / 0 | 0% | 100% |
| ML.NET SDCA | 34.5% | 0.533 | 0 / 0 | 0% | 75.9% |
| SDCA with allowlisted character trigram TF-IDF | 34.5% | 0.533 | 0 / 0 | 0% | 75.9% |
| ML.NET FastForest one-vs-all | 31.0% | 0.381 | 0 / 0 | 0% | 31.0% |
| ML.NET LightGBM | 48.3% | 0.471 | 0 / 0 | 0% | 93.1% |
| SDCA runtime shadow, fixed thresholds | 20.7% | 0.421 | 0 / 2 | 79.3% | 20.7% |

An abstention counts as a missed correct classification. All trained estimators missed the precise class of the 12 holdout benchmark fixtures. SDCA and LightGBM confused them with dependencies. FastForest assigned them source-component labels. LightGBM identified five of six dependency folders and one of two build outputs. The runtime model abstained on all generated/dependency cases and two of four project roots. Its six suggestions agreed with fixture expectations. These sample sizes cannot validate score calibration or production merge error rates.

Mean top scores on correct and incorrect predictions were respectively 0.717 and 0.556 for SDCA, 0.478 and 0.456 for FastForest, and 0.537 and 0.486 for LightGBM. The values are model-specific. A repeat experiment reproduced the classification metrics and abstention counts. Adding character trigram TF-IDF over fixed feature tokens gave identical accuracy and macro F1 and increased the ML.NET model from 2,301 to 8,428 bytes. It stays in the training comparison.

The generated `evaluation.json` includes per-class precision and recall, confusion entries, score summaries and anonymized error rows. `Invoke-DiscoveryExperiment.ps1` regenerates the experiment. Folder models demonstrated no benefit over deterministic discovery. The relationship scoring port has no trained model or independent labeled relationship holdout. Automatic model classification remains disabled.
