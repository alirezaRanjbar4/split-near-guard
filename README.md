# Split Near Guard

An offline C#/.NET CLI that flags similar text across training and validation JSONL files before model evaluation. It compares sets of word shingles with exact Jaccard similarity. It is intended for small datasets: it does not use embeddings, understand meaning, train models, delete records or guarantee that data is leakage-free.

## Quick start

```sh
dotnet run --project src/SplitNearGuard -- examples/train.jsonl examples/validation.jsonl --threshold 0.5
```

The [synthetic example](examples/README.md) reports one pair at score 0.5 and exits 1. Exit 0 means no pair met the threshold; exit 2 means invalid arguments, input or file access, with no report on stdout.

Each UTF-8 JSONL line must have exactly two fields: `{"id":"case-1","text":"some input text"}`. IDs are nonblank, case-sensitive and unique within each file, at most 128 UTF-16 characters and cannot contain control characters. Text must be nonblank and at most 4096 UTF-16 characters. Duplicate or unknown properties and blank lines are rejected. A UTF-8 BOM is accepted.

Text is Unicode NFKC normalized, lowercased invariantly and split on whitespace. Punctuation remains part of tokens. Each set contains all contiguous shingles of the specified width (`--shingle-width`, integer 1–10, default 3); shorter texts use their whole token sequence as one shingle. The report records the selected width. Jaccard is intersection size divided by union size. Repeated shingles count once. A score at or above the supplied threshold matches; the default is 0.8, range 0–1. At threshold 0 even disjoint pairs match.

The JSON report includes input byte SHA-256 hashes, row counts, pair count, total matching pairs and at most the first 1000 matches in input order, with a truncation flag. It includes **record IDs and scores**, but not source text; treat IDs, counts and hashes as potentially sensitive. Inputs are read without modification.

For a CI log without record IDs, run the current source with `--max-matches 0`. Use a value from 0 to 1000 to keep a smaller sample. This option is available after 0.2.1.

```sh
dotnet run --project src/SplitNearGuard -- train.jsonl validation.jsonl --threshold 0.8 --max-matches 0
```

The limit changes only the detail list. The total and exit status still cover every pair. `matchesTruncated` is true when the total exceeds the number returned. Counts and file hashes remain visible. The comparison skips an intersection when even complete containment would fall below the threshold.
At threshold 0, every pair matches, so scores are calculated only for the returned details.

Each input is limited to 4 MiB, 500 rows and 16384 UTF-16 characters per JSON line. This exhaustive method examines up to 250,000 cross-file pairs and keeps shingles in memory. It is not a scalable corpus deduplicator. Input snapshots are not atomic if files change concurrently.

Similar wording may represent unrelated examples, and paraphrases, punctuation differences, short text edits and cross-language equivalents may be missed. Review matches rather than deleting data automatically. A clean report does not prove independence or valid evaluation.

## Installation and development

Hosted CI runs on Linux, Windows and Intel macOS. The workflow does not currently verify macOS ARM64.

From a checkout with the .NET 10 SDK:

```sh
dotnet test tests/Tests/Tests.csproj
dotnet pack src/SplitNearGuard/SplitNearGuard.csproj -c Release -o artifacts
```

When release assets are available, download the package and `SHA256SUMS.txt` from [GitHub Releases](https://github.com/alirezaRanjbar4/split-near-guard/releases) into a `download` folder, and verify the package checksum. Create `NuGet.Config` beside that folder:

```xml
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="./download" />
  </packageSources>
</configuration>
```

Then install with the .NET 10 SDK:

```sh
dotnet tool install SplitNearGuard.Tool --version 0.2.1 --tool-path ./tool --configfile ./NuGet.Config
./tool/split-near-guard examples/train.jsonl examples/validation.jsonl --threshold 0.5
```

The installed tool requires the .NET 10 runtime. A checksum supplied with a package detects accidental corruption, not authorship.

See [contributing](CONTRIBUTING.md), [roadmap](ROADMAP.md), [changelog](CHANGELOG.md) and [license](LICENSE). Existing tools include [AllenAI Duplodocus](https://github.com/allenai/duplodocus), which handles larger corpora with exact and MinHash deduplication; this project instead offers a bounded, exhaustive C# cross-split check. For general leakage guidance see [scikit-learn’s common pitfalls](https://github.com/scikit-learn/scikit-learn/blob/main/doc/common_pitfalls.rst).
