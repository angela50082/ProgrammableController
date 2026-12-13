# 可编程控制器 / Programmable Controller

Barotrauma 1.15 的 PLC + 火控雷达 mod。

## 内容

- **可编程控制器**：8 进 8 出，IL / 表达式两种程序，20Hz 总线，多台级联；程序随潜艇存档。
- **火控雷达**：扇区扫描、最近目标、炮塔自动瞄准（炮管转轴 + 提前量 + 每帧更新）、无限弹药、目标黑名单（舱内/名字/临时）。

> 本发布版只包含以上两件物品。航点地图、避障声呐、定位器仍在开发中，不在此版本中。

## 安装

1. 创意工坊：[可编程控制器 (Programmable Controller)](https://steamcommunity.com/sharedfiles/filedetails/?id=3855612903)，订阅后在 Mods 里启用。
2. 首次加载含 C# 程序集的 mod 时，游戏会询问是否允许运行，选择允许。

## 快速开始

- 制造台：**可编程控制器**（塑料×2、铜×4、锡×4）；**火控雷达**（塑料×2、铜×4、锡×4、FPGA×1）。
- PLC：导航终端/传感器 → `signal_in1..8`；`signal_out1..8` → 引擎/炮塔/水泵。选中 PLC 按 E 打开界面写程序。
- 雷达：`enable_in` 接开关；炮塔的 `position_in` 可以被雷达直接驱动（同船 `turret` 标签）。
- 示例程序在 `Programs/`：`program.txt`（四喷口矢量推进，IL）、`rail_torpedo_bus.txt` + `coilguns_bus.txt`（轨道炮/鱼雷/电磁炮 + 总线）。

## 火控雷达黑名单

炮塔在外壳上，炮弹会先打在船壳上，所以**钻到船里的怪打不到**。雷达默认把“舱内目标”拉黑，改打舱外目标；
它们仍然会被轨道炮核弹头的**范围伤害**命中，所以拉黑不会漏怪。舱内只剩黑名单目标时雷达输出 `detected=0`、炮塔停火。

- 规则：`BlacklistInsideHulls`（默认开）、`BlacklistOwnSubOnly`（只拉黑本艇）、`BlacklistNames`（按名字/种类，逗号分隔）。
- 输出：`blacklist_out`（数量）、`blacklist_name_out`（前 4 类）。
- 选中雷达按 E 可查看/编辑。

## 已知限制

- 多人下程序文本/黑名单的运行时修改不做服务器同步（随存档保存）。
- 不支持 IME，程序只能敲 ASCII。
- **不与 SACS / Enhanced Autopilot 的控制分析兼容**：对方要求推进器推力方向在校准期间固定，本 mod 的矢量分配会转喷口，两者模型冲突。

## 授权

MIT。
