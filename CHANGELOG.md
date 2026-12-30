# Changelog

## Unreleased

Add `--max-matches` for compact reports, including zero for counts without IDs. Skip impossible matches using the exact set-size bound and scan the smaller set for each remaining pair.

At a zero threshold, count remaining pairs without computing their scores once the detail limit is reached.

Run macOS CI on the Intel runner after repeated ARM64 runner capacity cancellations.

## 0.2.1

Make `--version` report the package assembly version instead of a stale hard-coded value.

## 0.2.0

Added a configurable word-shingle width from 1 to 10, retaining 3 as the default. Reports include the selected width.

## 0.1.0

Initial offline cross-split word-trigram Jaccard audit, bounded reports, synthetic example and tests.
