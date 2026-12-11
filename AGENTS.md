# 静态单东尼（SSA）开发指南

本文件适用于整个仓库。角色 Mod 作者可以从第一节走完接入流程，修改 SSA 宿主、卡牌定义或生成器时请同时参考第二节。

## 为角色 Mod 接入 SSA

1. **确定依赖和加载时机。** 如果希望玩家单独使用原角色，可以把接入代码放进独立适配 Mod，让它的清单依赖原角色和 `StaticSingleAnthony`，并设置 `affects_gameplay: true`。游戏侧引用宿主构建出的 `StaticSingleAnthony.dll`，将引用的 `Private` 设为 `false`。宿主 DLL 已包含 IR 和 Core 类型。适配器初始化时调用 `SsaCharacterModApi.EnsureApiVersion(1, "你的适配器名")`，在首次建池前完成注册。[宿主 API](src/StaticSingleAnthony.Mod/SsaCharacterModApi.cs)
2. **先写一对能对照原卡的定义。** 基础和升级共用稳定的 `CardShell.Id`。分别填写费用、X 费或蓝星、类型、稀有度、目标、关键词及标签。用 `Prelude` 表达支付和出牌条件，`Passives` 表达牌在特定区域生效的能力，`Body` 表达出牌效果。每一版都运行 `SsaValidator.Validate`，用中英文卡面、升级差异和战斗结果核对原卡。再逐步扩展参考库。[IR 与操作指南](docs/ssa-ir-and-ops.md)
3. **注册角色机制。** 优先组合已有操作。新资源、能力、衍生牌、计数器等使用带 Mod 前缀的稳定 ID，同一 ID 同时用于描述、估价和运行时绑定。比如资源通过 `ExtensionRegistry.RegisterResource` 描述，通过 `RegisterResourceRuntime` 绑定游戏中的读取、获得和支付。新原子操作通过 `RegisterCustomOp` 接入，提供双语措辞、预算、升级规则和执行语义。用角色作用域及合成开关表达可用范围。检查常规与自由混沌两种模式。
4. **注册卡池。** 用 `CharacterPoolProfile` 声明角色 ID、各稀有度的攻击／技能／能力槽数和生成权重。把角色类型、原牌池类型、能量配色、卡框和三类原画来源交给 `RegisterCharacter`。通过 `referenceCards` 提交基础参考牌，通过 `referenceUpgradePairs` 提交对应升级。仅供展示或多人使用的牌可设 `ExcludeFromSynthesis`。需要替换初始牌组或接入自定义百科筛选器时，分别提供 `startingDeckBuilder` 或 `libraryFilterResolver`。[注册和验证实现](src/StaticSingleAnthony.Mod/SsaRunManager.cs)
5. **稳定槽位身份。** 小规模试作可以用宿主分配的外部槽库。需要长期维护独立存档身份时，一起提供 `customCardSlotTypes` 与 `customSsaCardPoolType`。槽数至少覆盖 `Profile.TotalCards`。发布后保留槽类型、顺序和角色 ID，扩容时追加槽位。使用注册描述对象时，可先调用 `ValidateCharacterRegistration` 查看缺项。[外部槽库实现](src/StaticSingleAnthony.Mod/SsaCardPools.cs)

下面是使用宿主槽库的最小注册调用。把示例中的角色与牌池类型换成自己的游戏模型，`profile` 是上一步建立的配额，`pairs` 的类型为 `IReadOnlyList<(SsaCard Base, SsaCard Upgraded)>`。宿主内的完整注册示例见 [SsaRunManager.EnsureBuiltInsRegistered](src/StaticSingleAnthony.Mod/SsaRunManager.cs)。

```csharp
SsaCharacterModApi.EnsureApiVersion(1, "MyCharacterAdapter");
SsaCharacterModApi.RegisterCharacter(
    profile, typeof(MyCharacter), typeof(MyCardPool),
    energyColorName: "my_character",
    referenceCards: pairs.Select(pair => pair.Base).ToArray(),
    referenceUpgradePairs: pairs);
```

## SSA 项目维护标准

- **卡牌范围以当前版本原版百科为准。** 覆盖角色初始、奖励、角色先古和商店无色牌的基础与升级。单人合成还要核对原版多人限制。v0.115.0 的基线为 611 张百科牌、568 张单人参考牌，其中包含全部 12 张角色先古牌。游戏更新后从原版名单重算，再更新配额断言和日志。
- **机制变更要贯通实际调用路径。** IR 和验证在 `StaticSingleAnthony.IR`，卡牌、注册、估价、合成与双语渲染在 `Core`，无头解释器在 `Runtime`，Harmony 接管与游戏执行在 `Mod`。通用扩展走公开注册 API。触发时机、次数、目标或费用变更时，用一个能区分新旧行为的场景比较原版、游戏绑定和模拟结果。
- **生成结果要能跨存档和联机复现。** 保持相同输入与种子的确定性。真实续局优先读取已存的基础及升级 IR，沿用既有槽号、名称与原画。修改快照时覆盖旧档、缺槽、重复读取，以及多人重连和历史视图使用的路径。[快照接管](src/StaticSingleAnthony.Mod/SsaPoolPatches.cs)
- **区分正式续局和临时反序列化。** 地图预测等 Mod 会在游戏进行中调用 `RunState.FromSerializable` 复制玩家。构造副本应沿用当前卡池，不能改变正式对局的槽位、随机模式或激活状态。规范化一份独立存档时，快照应来自这份输入。复测时分别在只有原版初始牌、已获得并升级 SSA 牌时打开地图商店预测，再核对后续奖励、商店和保存退出后的续局。另用普通无 SSA 存档检查原版卡池。
- **提交前验证并记录边界。** 在仓库根目录运行下列命令。构建宿主需要本机游戏和匹配的 RitsuLib，可用 `STS2_GAME_DIR` 指定游戏目录。涉及宿主钩子时，除无头测试外还要检查对应游戏版本的方法签名和调用顺序，并注明做过哪些离线或实机验证。

```powershell
dotnet build StaticSingleAnthony.slnx -c Release
dotnet run --no-build -c Release --project tests/StaticSingleAnthony.Tests
```

改动读档或快照钩子时，构建后再执行 `pwsh -NoProfile -File tests/PreviewLoad.Tests.ps1`。该回归直接调用宿主补丁，覆盖重复预览、含生成牌的副本、独立存档的快照归属和普通存档续局。

尚未发布的改动继续写入 [CHANGELOG.md](CHANGELOG.md) 的 **0.2.0** 条目。项目和清单的版本号在确定下次发布时再同步调整。
