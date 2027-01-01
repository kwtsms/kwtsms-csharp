# Changelog

All notable changes to this project will be documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed
- A Kuwait number without 965 gets a clear message: add 965 in front.

## [0.10.0] - 2027-01-01

### Changed
- One API call takes up to 500 numbers, before 200. A longer list is split into groups of 500.
- The list of error codes matches the API documentation: ERR005 and ERR034 are gone.

### Fixed
- Bug fixes.
## [0.9.0] - 2026-12-30

### Added
- `UNKNOWN_OUTCOME` result code for a send that may have reached kwtSMS but got no clear answer. Such a send is never retried automatically.
- Optional `clientRef` on `Send()`, so that the same send is not made twice by one client instance. It works with up to 200 numbers per call; with more, nothing is sent and the result is `ERR_INVALID_INPUT`.
- `REFERENCE_REUSED` result code: a reference used again for a different message is refused and nothing is sent.
- `SendResult.Errors` lists the failed batches of a bulk send.

### Changed
- Message cleaning keeps text such as "1 < 2", and phone numbers with digits other than 0-9, Arabic or Persian are refused.

### Fixed
- Bug fixes.

## [0.8.1] - 2026-12-24

### Changed
- The client writes a log file only when you give it a path. If you want a log, use a full path outside any web folder. A path that you already set in `KWTSMS_LOG_FILE` stays in use. Delete any `kwtsms.log` that an older version left in your project folder.

## [0.8.0] - 2026-12-20

### Added
- Error codes ERR034, ERR035, ERR036, ERR037 (HTTPS required).

### Changed
- Breaking: credit values keep decimals: `SendResult.PointsCharged` is `double?` (was `int?`).
- Credit values use the exact decimal values when the API sends them.
- KWTSMS_TEST_MODE accepts 1, true, yes or on, in any case, like the other kwtSMS libraries.

### Fixed
- Bug fixes.

## [0.7.0] - 2026-11-06

Versions 0.4.0, 0.5.0 and 0.6.0 below were never published to NuGet (the latest NuGet version was 0.3.0). Their changes reach NuGet with 0.7.0.

### Added
- Client identifies itself with name and version; optional app name argument.

### Changed
- `SendWithRetry()` retry options updated.
- Package author and license holder are now kwtSMS.

## [0.6.0] - 2026-03-13

### Fixed
- Bug fixes.

### Removed
- Unused `BulkSendResult` class.

---

## [0.5.0] - 2026-03-13

### Added
- Per-country phone validation.
- Trunk prefix handling in phone normalization.

---

## [0.4.0] - 2026-03-13

### Removed
- Built-in CLI, replaced by the standalone [kwtsms-cli](https://github.com/kwtsms/kwtsms-cli).

---

## [0.3.0] - 2026-03-07

### Added
- Raw API example.
- Live bulk send integration tests.

## [0.2.0] - 2026-03-06

### Added
- About kwtSMS, Prerequisites, Phone Number Formats, FAQ and Help & Support sections in README.

### Changed
- Credential placeholders updated across docs and examples.

## [0.1.1] - 2026-03-06

### Fixed
- Bug fixes.

## [0.1.0] - 2026-03-06

### Added
- Initial release of KwtSMS C# client library.
- `KwtSmsClient` with `Send`, `Balance`, `Verify`, `Validate`, `SenderIds`, `Coverage`, `Status` and `Dlr`.
- `FromEnv()` factory.
- Phone and message utilities.
- Error code map with developer-friendly messages.
- Automatic batching and retry for bulk sends.
- `SendWithRetry()`.
- JSONL logging.
- Multi-target: netstandard2.0, net6.0, net8.0.
- Test suite and CI/CD.
