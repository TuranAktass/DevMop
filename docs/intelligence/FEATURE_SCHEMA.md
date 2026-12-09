# Folder feature schema v1

`FolderFeatureSchema.Names` is the ordered schema. Numeric features use raw Boolean bits, `log2(1 + count)` and a source fraction. Depth is capped at 32. Fields cover observed immediate/descendant folders and files, marker counts, logical bytes, Git status, .NET solutions and build units, ecosystem markers, a fixed vocabulary of dependency/output/fixture names, numeric suffix presence, sibling shape counts, distribution evidence and parent markers.

Each row represents one observed folder. Candidate sampling includes roots, their immediate children, marker folders, Git boundaries, and classification changes. This keeps storage proportional to folder observations. No file identity, raw name, absolute path, manifest content, credential, remote or source code enters feature vectors. Project/group IDs are independent random export identifiers. The training comparison derives character trigram TF-IDF only from fixed flag names such as `dependency`, `fixture` and `distribution`. Those derived features are confined to the training tool.

Exact global logical and allocated storage are separate from these features. v1 includes logical storage only. Feature extraction has its own timing, separate from model inference. Relationship schema 1 uses ancestor distance, same scan-root status, common technology and component-count difference.
