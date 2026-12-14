# 可编程控制器 / Programmable Controller

Barotrauma 1.15 的工业控制 mod：一台 **8 进 8 出 PLC** + 一套 **火控雷达**，用游戏内的信号线把导航终端、炮塔、引擎、水泵串起来。

> **对外发布版只包含：可编程控制器、火控雷达。**
> 航点地图、避障声呐、定位器还在开发中，不随发布版提供（源码仍在仓库里，见路线图）。

## 功能

### 可编程控制器（`programmablecontroller`）
- 8 路模拟/开关输入，8 路输出；输出是“保持/电平”语义，适合持续触发炮塔。
- 两种编程模式（自动识别）：
  - **表达式语言**：`a = in1 * 2;`、`if (a > 10) { out1 = 1; }`，变量跨扫描保持；
  - **旧指令表（IL）**：`LD/LDI/AND/OR/OUT/SET/RST/TON/CTU/MOV/ADD/SUB/MUL/DIV/AOUT/ATAN2/SQRT/SIN/COS/ASIN/MBW`。
- 软元件：X0–7、Y0–7、M0–63、T0–15、C0–15、D0–31；模拟输入 `D100–D107`。
- **总线**：`BusAddress` 1–247，帧格式 `目标,命令,寄存器[,值]`，20Hz 合并发送；多台 PLC 级联。
- 游戏内窗口：程序编辑、端口监视、示例加载、`Programs/*.txt` 存/读。
- 程序文本存在物品上，随潜艇存档。

### 火控雷达（`firecontrolradar`）
- 扫描半径内目标，输出最近目标的方位角/距离/相对坐标；支持扇区（`MinAngle/MaxAngle`）。
- 直接接管同船 `turret` 标签的炮塔：
  - 从炮管转轴瞄准（和潜望镜几何一致）；
  - 每帧更新角度（搜索仍按 `ScanInterval`）；
  - 按装填弹药估算弹速做提前量；
  - 有人用潜望镜时自动让开；目标切换带迟滞；
  - 无限弹药（克隆装弹器里的同型炮弹）。
- **黑名单**：舱内目标（船壳挡住，炮塔打不到）、名字/种类、临时单体；输出 `blacklist_out` / `blacklist_name_out`。
- 选中雷达按 E：查看/编辑黑名单原因、规则、手动名单，可“拉黑当前目标”。

## 安装

### 创意工坊
[可编程控制器 (Programmable Controller)](https://steamcommunity.com/sharedfiles/filedetails/?id=3855612903)

订阅后在 Mods 里启用。

### 手动
把 `dist/ProgrammableController` 整个文件夹放到：

```
<Barotrauma>/LocalMods/ProgrammableController/
```

然后在游戏 Mods 菜单启用。首次加载带 C# 程序集的 mod 时，游戏会询问是否允许。

## 快速开始

1. 在制造台做一台 **可编程控制器**（塑料、铜、锡）和一台 **火控雷达**（塑料、铜、锡、FPGA）。
2. 接线：导航终端/传感器 → `signal_in1..8`；`signal_out1..8` → 引擎/炮塔/水泵。
3. 选中 PLC 按 **E** 打开界面，写程序（或从 `Programs/` 读示例），点“应用”。
4. 雷达：`enable_in` 接开关，炮塔接 `position_in`，雷达的 `angle_out` 可以接 PLC 做扇区逻辑；雷达自己也会直接瞄准带 `turret` 标签的炮塔。

示例程序见 [`Programs/`](Programs)：
- `program.txt`：四喷口矢量推进（IL，含压载切换）；
- `rail_torpedo_bus.txt` + `coilguns_bus.txt`：轨道炮/鱼雷/电磁炮 + 总线 + 雷达；
- 语言/指令表细节见 [docs/USAGE.md](docs/USAGE.md)。

## 文档

- [docs/USAGE.md](docs/USAGE.md)：语言/指令表/示例/黑名单细节
- [docs/AUTOPILOT-DESIGN.md](docs/AUTOPILOT-DESIGN.md)：自动驾驶终端（SACS-NG）工程设计
- [AI-GUIDE.md](AI-GUIDE.md)：逆向与实现笔记

## 从源码构建

需要 **Barotrauma 1.15.38.1** 和 **.NET 8 SDK**。

1. 把仓库放到 `<Barotrauma>/LocalMods/ProgrammableController`（或任意位置，见下）。
2. **关掉游戏**（否则 DLL 被占用），然后：

   ```bash
   dotnet build Source/ProgrammableController.csproj -c Release
   ```

   输出到 `Windows/net8.0/ProgrammableController.dll`。
3. 不在 `LocalMods` 里时，指定游戏目录：

   ```bash
   dotnet build Source/ProgrammableController.csproj -c Release -p:BarotraumaDir="C:\\Path\\To\\Barotrauma\\"
   ```

4. 生成/更新发布包：

   ```bat
   package-release.cmd
   ```
   会把运行时文件同步到 `dist/ProgrammableController`；加 `stage` 参数会再复制到 `LocalMods/ProgrammableControllerRelease` 用于创意工坊发布。

## 发布到创意工坊（维护者）

见 [docs/WORKSHOP.md](docs/WORKSHOP.md)。简述：

1. 关游戏 → `package-release.cmd stage`；
2. 启动游戏 → **Mods → Publish** → 选 `Programmable Controller (Release)`；
3. 标题/描述/版本/标签/预览图（`dist/ProgrammableController/preview.png`）→ Publish。

> 发布包与开发版（本仓库根目录的 `filelist.xml`）是**两个**内容包：开发版含实验组件，发布版只含 PLC + 雷达。不要同时启用两者（物品 identifier 会重复）。

## 路线图

- [x] PLC（IL + 表达式 + 总线）
- [x] 火控雷达（瞄准 + 无限弹药 + 黑名单）
- [ ] 航点地图（地形渲染，依赖 `LevelMap`）——实验
- [ ] 避障声呐 / 定位器——实验
- [ ] 多人同步、更多示例、英文文档

## 已知限制

- 多人下程序文本/黑名单的运行时修改不做服务器同步（随存档保存）。
- 不支持 IME，程序只能敲 ASCII。
- 目前 **不做** 和 SACS/Enhanced Autopilot 的控制分析兼容：对方要求推进器推力方向在校准期间固定，而本 mod 的矢量分配会转喷口；二者模型冲突。

## 授权

MIT，见 [LICENSE](LICENSE)。

## English

A Barotrauma 1.15 mod adding an 8-in/8-out **PLC** (IL + expression language, 20 Hz bus) and a **fire-control radar** (sector scan, smooth turret aiming, lead prediction, infinite ammo, target blacklist).
Public release ships the PLC and the radar only; the waypoint map / obstacle sonar / position sensor are experimental and not included yet.
