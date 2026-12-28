# Changelog

## [0.6.0](https://github.com/fuji97/mpcfill-manager/compare/v0.5.1...v0.6.0) (2026-12-28)


### Features

* **pdf:** add Silhouette cut test sheets ([9e5f224](https://github.com/fuji97/mpcfill-manager/commit/9e5f22472941673b689623dc107032a3b2bb5a95))
* **print:** preview and select print pages ([#56](https://github.com/fuji97/mpcfill-manager/issues/56)) ([74aa504](https://github.com/fuji97/mpcfill-manager/commit/74aa504a55b4f74c02c7a3cf4900cbd626f447b1))

## [0.5.1](https://github.com/fuji97/mpcfill-manager/compare/v0.5.0...v0.5.1) (2026-11-20)


### Bug Fixes

* **import:** show import progress and keep group view state ([#54](https://github.com/fuji97/mpcfill-manager/issues/54)) ([8ce9aff](https://github.com/fuji97/mpcfill-manager/commit/8ce9affb399b514a3c9b6a60bf1c0f6ca6cf76c5))
* **scryfall:** load Scryfall images through the app HttpClient and polish UI ([#52](https://github.com/fuji97/mpcfill-manager/issues/52)) ([5519c0e](https://github.com/fuji97/mpcfill-manager/commit/5519c0ec126293106fd69ee1360d97513fcfa448))

## [0.5.0](https://github.com/fuji97/mpcfill-manager/compare/v0.4.0...v0.5.0) (2026-11-19)


### Features

* open a .mpcproj dropped on the window ([#49](https://github.com/fuji97/mpcfill-manager/issues/49)) ([27c5fe6](https://github.com/fuji97/mpcfill-manager/commit/27c5fe69578e7b3593aa6a975e639dece5d4f9cc))
* **project:** add Open recent submenu to the File menu ([#50](https://github.com/fuji97/mpcfill-manager/issues/50)) ([1a0b378](https://github.com/fuji97/mpcfill-manager/commit/1a0b3782b157280fd22aadb3e71f0a2d7960b66e))
* **project:** add undo and redo for project edits ([#51](https://github.com/fuji97/mpcfill-manager/issues/51)) ([c3480ac](https://github.com/fuji97/mpcfill-manager/commit/c3480ac29e5a9736ce9ca7733d3b675833e61884))
* **search:** confirm picker tile on click, double-click or Enter ([#46](https://github.com/fuji97/mpcfill-manager/issues/46)) ([2de306c](https://github.com/fuji97/mpcfill-manager/commit/2de306c3ce50a83f12e369acf1c73a99e13a12a2))


### Bug Fixes

* **search:** restore saved catalogue filters on startup ([#48](https://github.com/fuji97/mpcfill-manager/issues/48)) ([6eee41a](https://github.com/fuji97/mpcfill-manager/commit/6eee41a7bf65a00fd260b27b2980689b5cbe9254))

## [0.4.0](https://github.com/fuji97/mpcfill-manager/compare/v0.3.0...v0.4.0) (2026-11-19)


### ⚠ BREAKING CHANGES

* **cardback:** card backs are per group; the global project back and the conflict dialog are removed, and new projects use the <groupBacks> format.

### Features

* **cardback:** move card backs to groups with an app-wide default ([#42](https://github.com/fuji97/mpcfill-manager/issues/42)) ([fed1322](https://github.com/fuji97/mpcfill-manager/commit/fed13225e60a1ef7193a1806ee0322f93984d89d))
* **cards:** add card context actions, click-to-update, card sizes, and sticky group headers ([#41](https://github.com/fuji97/mpcfill-manager/issues/41)) ([f27fa3f](https://github.com/fuji97/mpcfill-manager/commit/f27fa3f59ccaaa2722356e7f73a0d4714f51669c))
* **project:** restore the last session and mark unsaved changes ([#40](https://github.com/fuji97/mpcfill-manager/issues/40)) ([ea8d3e7](https://github.com/fuji97/mpcfill-manager/commit/ea8d3e71a4e4c7a258e63654bd08d21a906d9d4c))
* **scryfall:** bind cards to Scryfall and add cards from it ([e8fcc56](https://github.com/fuji97/mpcfill-manager/commit/e8fcc563b2f419fbaf1b5dec7b0b2223da2245da))


### Bug Fixes

* **ui:** correct title bar scaling, hide accelerator tooltips, and repair deck import ([#39](https://github.com/fuji97/mpcfill-manager/issues/39)) ([e4c57a5](https://github.com/fuji97/mpcfill-manager/commit/e4c57a567d0214c52c7faab985eee3df268baf7a))

## [0.3.0](https://github.com/fuji97/mpcfill-manager/compare/v0.2.0...v0.3.0) (2026-11-16)


### Features

* **ui:** print flows, export dialog, picker and menu-bar top bar ([8646dcf](https://github.com/fuji97/mpcfill-manager/commit/8646dcff5b760c40b33818c33bd49eaf49b3a5b5))

## [0.2.0](https://github.com/fuji97/mpcfill-manager/compare/v0.1.4...v0.2.0) (2026-10-27)


### Features

* **export:** add PDF back placement and orientation options ([87677ff](https://github.com/fuji97/mpcfill-manager/commit/87677ff801c227157770c118adbb899a53384df6))

## [0.1.4](https://github.com/fuji97/mpcfill-manager/compare/v0.1.3...v0.1.4) (2026-10-26)


### Bug Fixes

* **deps:** replace ImageSharp with SkiaSharp and patch Pkcs ([#12](https://github.com/fuji97/mpcfill-manager/issues/12)) ([e302257](https://github.com/fuji97/mpcfill-manager/commit/e30225784c1909a3ebc2d731639b68350ba931a7))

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
