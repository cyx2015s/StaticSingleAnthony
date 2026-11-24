# StaticSingleAnthony (SSA)

**StaticSingleAnthony** is a clean-slate, compiler-inspired card pool synthesizer and IR architecture for Slay the Spire 2 modding:

- **`StaticSingleAnthony.IR`**: MLIR-style region-scoped Typed SSA intermediate representation, strict Def-Use & lifetime validator, and alpha-renamed structural canonicalizer.
- **`StaticSingleAnthony.Core`**: Open extension registry (Tokens, Resources, Predicates, Events, Powers, Rules, Custom Keywords/Ops), abstract-interpretation cost model, local SSA rewrite upgrader, bilingual pretty-printer with pure-expression inlining, and constrained synthesizer.
- **`StaticSingleAnthony.Tests`**: Zero-dependency verification suite covering native STS2 card lowering, ratio/structural upgrades, static error rejection, and third-party (`LexNinja` / 东尼蕾忍) extension synthesis.

## Run

```powershell
dotnet run --project .\tests\StaticSingleAnthony.Tests\StaticSingleAnthony.Tests.csproj -c Release
```
