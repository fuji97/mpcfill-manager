# Changelog

## [0.2.0](https://github.com/fuji97/mpcfill-manager/compare/v0.1.3...v0.2.0) (2026-10-04)


### Features

* add atomic file and scoped temp directory helpers + crash log ([c7f726c](https://github.com/fuji97/mpcfill-manager/commit/c7f726c6ce7fac26882aee14bd7b339a0312a78a))
* harden .mpcproj save/load with stream caps and per-slot placeholders ([c27aced](https://github.com/fuji97/mpcfill-manager/commit/c27aceddf972fb54bd6cb25b6063909e947b813f))
* track project dirtiness and provide a clean Reset for MainViewModel ([46e3276](https://github.com/fuji97/mpcfill-manager/commit/46e32767bed8f6571d6fb771df0ca1b172c283f3))


### Bug Fixes

* harden package export against path traversal and backup leaks ([2664c85](https://github.com/fuji97/mpcfill-manager/commit/2664c859a92c53407753324bbdc392cfd7542e94))
* **packaging:** include app PRI in published builds ([#2](https://github.com/fuji97/mpcfill-manager/issues/2)) ([1874eea](https://github.com/fuji97/mpcfill-manager/commit/1874eea84d3127be68e4d705bac6699b95b47081))
* **packaging:** rebuild stale PRI before release publish ([#5](https://github.com/fuji97/mpcfill-manager/issues/5)) ([7c19bed](https://github.com/fuji97/mpcfill-manager/commit/7c19beda305ba423ad4775b1250d22bdae2f50b0))
* preserve cardback name and query across merges, flag backless files ([8d7a2c4](https://github.com/fuji97/mpcfill-manager/commit/8d7a2c417efc59be99ea05fe7151662f547ae2d5))
* **release:** drop package-name to avoid invalid branch ref ([a87a05e](https://github.com/fuji97/mpcfill-manager/commit/a87a05e23bdd69a0e4327f013bf5529e9e89a83e))
* **release:** pin the bootstrap release to v0.1.0 ([051059f](https://github.com/fuji97/mpcfill-manager/commit/051059f3c2f8d0e9ba58e9c70b2708a1bafc1c1b))
* sanitize filenames by code points, not UTF-16 code units ([7805267](https://github.com/fuji97/mpcfill-manager/commit/780526787ca7832e977cbf1691ef2a6f2df106fc))
* **search:** draw loading spinner above existing results ([#7](https://github.com/fuji97/mpcfill-manager/issues/7)) ([b59e2ee](https://github.com/fuji97/mpcfill-manager/commit/b59e2eee54c4ffd35ff1709b0afe6f8e90872d59))
* **search:** retry rate-limited searches and name picked art ([088db60](https://github.com/fuji97/mpcfill-manager/commit/088db609dc64370cfbd7facd4f1821ba893f0e44))
* stricter XML parsing and atomic order.xml writes ([a21caa8](https://github.com/fuji97/mpcfill-manager/commit/a21caa8cc4ac2eecd9c8927a5b8a20b0b3f2d3f7))
* **tests:** remove race in AutofillImagePipeline cancellation test ([a0593a6](https://github.com/fuji97/mpcfill-manager/commit/a0593a6daa6e4291120b5847f5866dc8850a5942))

## [0.1.3](https://github.com/fuji97/mpcfill-manager/compare/v0.1.2...v0.1.3) (2026-10-04)


### Bug Fixes

* **search:** draw loading spinner above existing results ([#7](https://github.com/fuji97/mpcfill-manager/issues/7)) ([a2b282e](https://github.com/fuji97/mpcfill-manager/commit/a2b282e0ef24eeca6c7a64d978ceafdfacbaf7dd))

## [0.1.2](https://github.com/fuji97/mpcfill-manager/compare/v0.1.1...v0.1.2) (2026-10-04)


### Bug Fixes

* **packaging:** rebuild stale PRI before release publish ([#5](https://github.com/fuji97/mpcfill-manager/issues/5)) ([72ee908](https://github.com/fuji97/mpcfill-manager/commit/72ee908bb596d66486093247cbff1207c18dcc77))

## [0.1.1](https://github.com/fuji97/mpcfill-manager/compare/v0.1.0...v0.1.1) (2026-10-04)


### Bug Fixes

* **packaging:** include app PRI in published builds ([#2](https://github.com/fuji97/mpcfill-manager/issues/2)) ([5243377](https://github.com/fuji97/mpcfill-manager/commit/524337707923789c973c5af3c8db7e8025ea2a72))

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
