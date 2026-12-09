# Known issues and limitations

| ID | Severity | Status | Description |
| --- | --- | --- | --- |
| KI-001 | High | Closed | Scanner, central safety and cleanup, SQLite persistence, CLI and desktop are implemented. DEV-053 records the clean Windows package and security test evidence. |
| KI-002 | Medium | Closed | The executor checks approved hashes and identities. Model cleanup resolves and verifies an immutable revision before planning and execution. |
| KI-003 | Medium | Limitation | The recovery schema rejects unknown fields, credential-bearing URLs and known token shapes. Keep credentials out of all user-supplied names and paths. |
| KI-004 | Low | Closed | DEV-003 Windows CI run `48120263317` passed with 16 executed tests. |
| KI-005 | Medium | Closed | Runtime adapters implement bounded reads, SQLite persistence and cancellation. |
| KI-006 | Low | Open | Local structured logging returns a typed IO error if another process holds the log file; cross-process append coordination is not yet implemented. |
| KI-007 | High | Closed | Cleanup checks ancestor identities, membership and reparse points at review, revalidation and mutation. The executor uses Windows handles where feasible. |
| KI-008 | Medium | Limitation | A verified remote model can later disappear or become inaccessible. Keep independent backups when long-term recovery matters. |
| KI-009 | Low | Limitation | Wake Up checks whether a known tool executable is visible on PATH. Package restore and project builds use manual recipes. |
| KI-010 | Low | Limitation | The per-user installer requires a fresh installation directory. Use the uninstaller before reusing that directory. Application state lives separately under local application data. |
