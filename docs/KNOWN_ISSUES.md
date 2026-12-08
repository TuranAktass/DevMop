# Known issues and limitations

| ID | Severity | Status | Description |
| --- | --- | --- | --- |
| KI-001 | High for release, expected during development | Open | No scanner, safety evaluator, cleanup executor, persistence, CLI, or desktop host exists yet. Do not use this repository for storage cleanup. |
| KI-002 | Medium | Open | Domain plan hashes and immutable recovery revisions are supplied metadata; later application and recovery tasks must verify them before any mutation. |
| KI-003 | Medium | Open | Domain recovery URL validation rejects user info and query strings, but arbitrary metadata strings cannot by themselves prove absence of secrets. Persistence, logging, and export layers must enforce redaction and safe schemas. |
| KI-004 | Low | Closed | DEV-003 Windows CI run `48120263317` passed with 16 executed tests. |
| KI-005 | Medium | Open | DEV-004 defines contracts but no adapters. Read bounds, durable persistence and cancellation behavior are not yet enforced by runtime implementations. |
| KI-006 | Low | Open | Local structured logging returns a typed IO error if another process holds the log file; cross-process append coordination is not yet implemented. |
| KI-007 | High for release, expected during development | Open | The read-only Windows adapter identifies the final path component without following its reparse point, but ancestor link validation and execution-time identity checks are not implemented until DEV-023 and related safety tasks. No deletion API is exposed. |

No destructive implementation is present. Severity describes the impact if an incomplete feature were incorrectly treated as release-ready, not an observed data-loss defect.
