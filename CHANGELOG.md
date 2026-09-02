# Changelog

## 0.1.0 (2026-09-02)


### Features

* add atomic file and scoped temp directory helpers + crash log ([9a98f59](https://github.com/repository-owner/mpcfill-manager/commit/9a98f59622203350fb6c13b8ec51d28f63054c51))
* harden .mpcproj save/load with stream caps and per-slot placeholders ([3fd9d9f](https://github.com/repository-owner/mpcfill-manager/commit/3fd9d9f84af0fa8c20df0e39fc1c4c69f780eaac))
* track project dirtiness and provide a clean Reset for MainViewModel ([a6b198a](https://github.com/repository-owner/mpcfill-manager/commit/a6b198a6e1328f55c2ca6af76eae54d14ad3d492))


### Bug Fixes

* harden package export against path traversal and backup leaks ([f7d8f7d](https://github.com/repository-owner/mpcfill-manager/commit/f7d8f7dc54e036304d4eaeee16c551875c0041f2))
* preserve cardback name and query across merges, flag backless files ([f36e6d8](https://github.com/repository-owner/mpcfill-manager/commit/f36e6d83046c31c0f3ec6b32e506ae7f7842ee9d))
* **release:** drop package-name to avoid invalid branch ref ([c8d0a10](https://github.com/repository-owner/mpcfill-manager/commit/c8d0a10c79226066a735402f4b19aaa02113abae))
* **release:** pin the bootstrap release to v0.1.0 ([a21828f](https://github.com/repository-owner/mpcfill-manager/commit/a21828fe10b8609752d81ff4709f888fe2d85b5e))
* sanitize filenames by code points, not UTF-16 code units ([41a3dd0](https://github.com/repository-owner/mpcfill-manager/commit/41a3dd0620d46e21acc66b6a631195f417c8a1e4))
* stricter XML parsing and atomic order.xml writes ([056c9f7](https://github.com/repository-owner/mpcfill-manager/commit/056c9f7d43fbe1e087a158a13bc9547d2055617b))
* **tests:** remove race in AutofillImagePipeline cancellation test ([06820f1](https://github.com/repository-owner/mpcfill-manager/commit/06820f1caf660582aa71a0e2c57c1b22cdf3d89e))

## Changelog

## Unreleased

The initial `v0.1.0` release will include:

- Importing, validating, editing, grouping, and safely merging MPC Autofill orders.
- Self-contained `.mpcproj` projects with custom images and transactional package export.
- Card and cardback search with reusable filters, metadata, and dead-link detection.
- Normal and Silhouette-compatible PDF exports with full-resolution fronts and backs.
- Native browser Autofill setup, preflight, progress handling, and review-only browser handoff.
- Unsigned self-contained x64 and ARM64 setup programs and portable archives.
