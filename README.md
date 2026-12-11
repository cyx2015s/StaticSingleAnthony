# StaticSingleAnthony (SSA)

**StaticSingleAnthony** 是一个面向《杀戮尖塔 2》Modding 的编译器风格强类型 Region-SSA 卡池合成与运行时执行架构：

- **`StaticSingleAnthony.IR`**：词法作用域 Region-SSA 中间表示、Def-Use 与跨回合捕获静态校验器，以及结构规范化/去重引擎。
- **`StaticSingleAnthony.Core`**：开放式扩展注册表（资源、衍生牌、能力、充能球、牌面谓词、事件、规则、自定义关键字与宏代码段）、抽象解释估价模型、局部重写自动升级器、内联双语渲染器，以及基于 `CharacterFrequencyConfig` 闭环反馈的约束卡池合成器。
- **`StaticSingleAnthony.Runtime`**：内置无头战斗状态机与 SSA 解释执行器。
- **`StaticSingleAnthony.Mod`**：覆盖全部 6 个原版角色 + 无色牌的统一主体接管层，并向第三方 Mod 开放 `SsaCharacterModApi`。
- **`StaticSingleAnthony.Tests`**：独立自动化验证套件（原生卡降级、静态负例拦截、第三方扩展与全角色稀有度/机制分布校准）。

## 支持的语句与文档说明

角色 Mod 的接入步骤、注册示例和本项目的维护标准见 [AGENTS.md](AGENTS.md)。

当前版本 **0.2.0** 对应游戏 **v0.115.0**。SSA 收录原版百科中六名角色的初始牌、奖励牌、先古牌和商店无色牌，共 611 张，每张都包含升级版。单人随机合成使用其中的 568 张，包括全部 12 张角色先古牌。[更新日志](CHANGELOG.md)

- 完整 SSA IR 语句、控制流原语（**明确包含 `IfOp` 条件分支 `if / else` 及 `ResourceIfElse` 生成模式**）、角色频率权重及 `SsaCharacterModApi` 接入指南，请见 [SSA IR 与语句规范](docs/ssa-ir-and-ops.md)。
- 注：原版常规角色卡池预设默认将假想的 `ResourceIfElse` 权重设为 `0.0` 以贴合《杀戮尖塔 2》原版设计；`IfOp` / `ResourceIfElse` 在 IR 与执行器层完整支持，可在第三方 Mod、自定义配置或后续高变化模式中按需启用。

## 构建、测试与部署

```powershell
# 构建与全量测试
dotnet build .\StaticSingleAnthony.slnx -c Release
dotnet run --project .\tests\StaticSingleAnthony.Tests\StaticSingleAnthony.Tests.csproj -c Release --no-build

# 部署 Mod 至游戏目录
powershell -NoProfile -ExecutionPolicy Bypass -File .\scripts\deploy_mod.ps1
```

Steam 创意工坊更新由 GitHub Release 触发。发布和初始化方式见 [工坊发布流程](docs/workshop-release.md)。
