# 潜渊症模组开发笔记（数据获取 / 改模 / PLC 语言）

> 给后续接手的 AI 会话：这份文档记录了本模组（`LocalMods/ProgrammableController`）是怎么逆向、搭建和运行的。
> 所有路径以 `E:\vs\steam\steamapps\common\Barotrauma` 为根，游戏版本 **1.15.34.1**。

---


## 快速上手（给 AI 会话）

- 模组目录：`LocalMods/ProgrammableController`；游戏 DLL：`Windows/net8.0/ProgrammableController.dll`。
- 改 C#：编辑 `Source/*.cs` → 关游戏 → `cd Source && dotnet build`（输出自动到 `Windows/net8.0`）。
- 加组件：继承 `ItemComponent`，在 `Plugin.cs` 里 `Registrar.RegisterItemComponent<T>()`，再在 `Content/PLC.xml` 加物品。
- 改物品/文本：`Content/PLC.xml`、`Content/Texts/{English,SimplifiedChinese}/*.xml`（重启游戏生效）。
- 语言解释器：`Source/PLCLang.cs`（纯 C#，无游戏依赖，可离线单测）；界面：`Source/PLCUI.cs`。
- 程序库：`Programs/*.txt`（UTF-8，游戏内按文件名读写）。

## 一、如何获取潜渊症的数据

### 1. 游戏目录结构

| 路径 | 内容 |
|---|---|
| `Barotrauma.dll` / `BarotraumaCore.dll` | 游戏主程序集（C# / .NET 8），所有组件逻辑都在这里 |
| `Content/` | 原版内容：物品 XML、贴图、本地化文本 |
| `DLC/Home & Harbor/` | DLC 内容（等离子推进器、蜂群鱼雷等），带自己的程序集 |
| `LocalMods/` | 本地模组（我们的 mod 在这里） |
| `Submarines/.AutoSaves/` | 潜艇编辑器的自动存档（`.sub`） |
| `..\..\..\workshop\content\602960\` | Steam 创意工坊模组 |

### 2. 反编译 Barotrauma.dll（最有用的一步）

游戏没有源码，但可以用 ICSharpCode 的反编译器离线读取。做法：建一个临时 .NET 8 控制台项目，引用游戏自带的
`ICSharpCode.Decompiler.dll`，然后按类型反编译：

```csharp
var decompiler = new CSharpDecompiler(asmPath, new DecompilerSettings());
Console.WriteLine(decompiler.DecompileTypeAsString(new FullTypeName("Barotrauma.Items.Components.Turret")));
```

常用命令（工具放在临时目录，不在模组里）：

```bash
cd /c/Users/<user>/AppData/Local/Temp/btdecomp
dotnet run --no-build -- "E:/vs/steam/steamapps/common/Barotrauma/Barotrauma.dll" --list
dotnet run --no-build -- ".../Barotrauma.dll" Barotrauma.Items.Components.Turret > /tmp/turret.cs
dotnet run --no-build -- ".../BarotraumaCore.dll" Barotrauma.MathUtils
```

注意：`MathUtils` 在 `BarotraumaCore.dll`，大部分组件在 `Barotrauma.dll`，类型名要写全（含命名空间）。

### 3. 组件 XML 与本地化

- 物品定义：`Content/Items/**/*.xml`，DLC 在 `DLC/**/Content/Items`。
- 中文文本：`Content/Texts/SimplifiedChinese/SimplifiedChineseVanilla.xml`（DLC 是 `...DLC.xml`）。
- 查物品：先 grep 中文名拿到 `identifier`，再 grep identifier 找定义。

```bash
grep -rn "等离子推进器" "DLC/Home & Harbor/Content/Texts/SimplifiedChinese"
grep -rn "plasmathruster" "DLC/Home & Harbor/Content/Items"
```

### 4. 潜艇存档（.sub）

`.sub` 是 **gzip 压缩的 XML**（不是纯文本）。解压：

```js
const xml = zlib.gunzipSync(fs.readFileSync(path)).toString("utf8");
```

物品位置在 `<Item ... rect="x,y,w,h" Rotation="deg">`，炮塔角度范围在同物品的
`<Turret ... RotationLimits="min,max">` 属性里。**RotationLimits 是世界角度**（0=右、90=下）。

### 5. 已确认的关键游戏逻辑（实测/反编译）

| 事实 | 出处 |
|---|---|
| 炮塔 `BarrelRotation` 是世界角度；`position_in` 直接设目标角度（度） | Turret.cs |
| 引擎推力方向 = 喷口角 + 180° | Engine.GetRotatedVector |
| `set_force` 0–100，`AllowBackwardsThrust=false` 时负值被夹成 0 | Engine.ReceiveSignal |
| 导航终端 `velocity_y_out` 是**压载目标**（静息值 = (中立压载*100-50)*2），不是推力 | Steering.Update |
| 导航终端 `current_position_y` 是**深度**（向下为正） | Steering.Update |
| 引擎的 `User` 来自信号 `sender`；为 null 时技能系数 0.1，舰长操作最高 0.2 | Engine.Update |
| 炮塔转速上限 = `RotationSpeed*`（rad/s），默认 DLC 等离子推进器 0.7 | Turret.Update |
| 地形墙的碰撞层是 `Category.Cat8`，可用 `Submarine.PickBody` 射线检测 | LevelWall / Submarine |
| 组件注册：`PluginServiceProvider.GetService<IItemComponentRegistrar>().RegisterItemComponent<T>()` | Barotrauma.Plugins |
| 插件入口：`IBarotraumaPlugin`（Init / OnContentLoaded / Dispose），由 `filelist.xml` 的 `<PluginInfo>` 加载 | PluginLoader |

---

## 二、模组结构与本项目的改法

### 1. 目录

```
LocalMods/ProgrammableController/
├─ filelist.xml                 内容包入口（注册 PluginInfo / Item / Text）
├─ Content/
│  ├─ PluginInfo.xml            指向 Windows/net8.0/ProgrammableController.dll
│  ├─ PLC.xml                   物品定义（PLC、雷达、声纳、地图、定位器）
│  └─ Texts/{English,SimplifiedChinese}/*.xml
├─ Programs/                    程序库（.txt，游戏内“存到文件/从文件读”）
├─ Source/                      C# 源码（不参与游戏加载）
│  ├─ ProgrammableController.csproj
│  ├─ PLCComponent.cs           8进8出 PLC + 总线
│  ├─ PLCLang.cs                表达式语言解释器（无游戏依赖）
│  ├─ PLCTextEditor.cs          多行文本编辑器（GUI）
│  ├─ PLCUI.cs                  PLC 界面
│  ├─ RadarComponent.cs         火控雷达
│  ├─ ObstacleSonarComponent.cs 避障声纳
│  ├─ WaypointMapComponent.cs   航点地图
│  ├─ PositionSensorComponent.cs定位器
│  └─ Plugin.cs                 插件入口 + 组件注册
└─ Windows/net8.0/ProgrammableController.dll   ← 游戏加载的就是这个
```

### 2. 编译

```bash
cd LocalMods/ProgrammableController/Source
dotnet build
```

`csproj` 要点：

- `TargetFramework=net8.0`，`OutputPath=..\Windows\net8.0\`，`AppendTargetFrameworkToOutputPath=false`
- 引用游戏 DLL（`Private=false`，不复制）：`Barotrauma`、`BarotraumaCore`、`MonoGame.Framework.Windows.NetStandard`、`XNATypes`、`Farseer.NetStandard`
- **游戏开着的时候 DLL 被锁**，编译会报 MSB3021/MSB3027；先关游戏再 build。

### 3. 程序集元数据（必须）

插件加载器会检查 DLL：

```csharp
[assembly: AssemblyVersion("0.1.0.0")]
[assembly: AssemblyCompany("ProgrammableController")]      // Authors
[assembly: AssemblyMetadata("GameVersion", "1.15.34.1")]   // 必需
```

缺任何一个都会报 `MissingMetadata`。

### 4. 物品 XML 的要点

```xml
<Item identifier="programmablecontroller" ...>
  <Sprite texture="..." sourcerect="..." />
  <Body width="51" height="51" />
  <Holdable ... />
  <ConnectionPanel ...>
    <input name="signal_in1" />
    <output name="signal_out1" />
  </ConnectionPanel>
  <PLCComponent Program="..." BusAddress="0">   <!-- 元素名 = C# 类名 -->
    <GuiFrame relativesize="..." anchor="Center" style="ItemUI" />  <!-- 必须放在组件元素里 -->
  </PLCComponent>
</Item>
```

- 组件元素名必须和 C# 类名一致（注册后用名字匹配）。
- 想让组件能在编辑器里“可选中/有界面”：构造函数里 `IsActive = true; CanBeSelected = true;`。
- 想在编辑器属性面板里出现自定义字段：属性上必须同时有 `[Serialize(...)]` **和** `[Editable]`（只写 Serialize 不显示）。
- 连接面板的 `displayname` 是本地化 tag；自定义名字要在 mod 的 Texts 里加 `<connection.xxx>名字</connection.xxx>`。

### 5. 多人 / 网络注意点

- `Update` 在单机和客户端/服务端都会跑；程序文本存在物品的 `[Serialize]` 字段里，随存档同步。
- 我们发信号时把**输入信号的 sender 透传**给输出（`new Signal(...)` 是 internal，所以复制收到的 `Signal` 结构体、改 value/stepsTaken 再发），这样引擎能吃到舰长的驾驶技能加成。
- 程序文本的运行时修改（控制台/界面写入）目前**没有**做服务器同步，多人下需要各自写入。

---

## 三、PLC 语言（表达式语言）完整规范

### 1. 两种模式（自动识别）

- 如果程序第一个非空行的第一个词是 IL 助记符（`LD/LDI/AND/OR/OUT/SET/RST/TON/CTU/MOV/ADD/SUB/MUL/DIV/AOUT/ATAN2/SQRT/SIN/COS/ASIN/MBW` 及其比较形式），按**旧指令表**解释；
- 否则按**表达式语言**解释。

### 2. 表达式语言

```
// 注释
a = in1 * 2;            // 变量赋值
if (a > 10) { out1 = 1; } else { out1 = 0; }
```

- 变量：任意标识符，**不需要声明**，默认 0，**跨扫描保持**（可做积分/计数）。
- 输入：`in1`…`in8`（模拟量原始值，字符串转 double）。
- 输出：`out1`…`out8`，赋值即发送（只在值变化时发）。
- 寄存器：`d(i)` 读 D[i]，`d(i, v)` 写 D[i]（i=0..31）。
- 函数：`sin cos tan asin acos atan atan2 sqrt abs min max floor ceil round clamp pow sign`（三角函数**角度制**）。
- 总线：`mbr(addr, reg)` 读远端（缓存 0.5s，自动请求刷新）、`mbw(addr, reg, value)` 写远端。
- 向量输出：`outv(port, x, y)` → 发送字符串 `"x,y"`（接导航终端 `velocity_in`）。
- 运算符：`+ - * / %`、比较 `< > <= >= == !=`、逻辑 `&& || !`。
- 数字格式：`0.###`；除零返回 0；比较返回 1/0。

### 3. 旧指令表（IL，兼容保留）

每行一条，`;` 也可分隔；`//`/`#` 注释。

```
LD/LDI/AND/ANI/OR/ORI 位
LD>/LD</LD>=/LD<=/LD=/LD!= a b    （AND/OR 同理）
OUT/SET/RST 位
TON T# K#（0.1 秒制）、CTU C# K#
MOV 源 目标；ADD/SUB/MUL/DIV 源1 源2 目标
SQRT 源 目标；SIN/COS/ASIN 源 目标；ATAN2 y x 目标
AOUT 1-8 源
MBW 地址 寄存器 值    （总线写；地址/寄存器/值均可 K 或 D，受 acc 控制）
```

软元件：X0-7、Y0-7、M0-63、T0-15、C0-15、D0-31；模拟输入 `D100-D107`。
特殊位：`M8000` 常 ON、`M8013` 1Hz、`M8100-M8107` 输入1-8每收到一次信号的**单扫描脉冲**（按钮只发 "1" 不发 "0" 时用它翻转状态）。

### 4. 常用示例

**四喷口矢量推进（最优分配）**：

```
vx = in1; vy = in2;
A = atan2(vy, vx);
B = A + 180;
m = sqrt(vx*vx + vy*vy);
if (B >= 0.5 && B < 89.9)    { blocked = 4; lo = 0.5;   hi = 89.9; }
...
eps = asin(sin(delta) / 3);
out1 = m; out2 = a1; ...
```

**扇区火控（4 轨道炮 + 5 电磁炮 + 2 组鱼雷，总线版）**：见 `Programs/rail_torpedo_bus.txt`、`Programs/coilguns_bus.txt`。

**航点巡航**：

```
x = in1; y = in2;
dx = tx - x; dy = ty - y;
d = sqrt(dx*dx + dy*dy);
if (d < 80) { out4 = 1; }
speed = clamp(d * 0.4, 15, 100);
out2 = cos(atan2(dy, dx)) * speed;
out3 = sin(atan2(dy, dx)) * speed;
```

### 5. 总线协议

帧格式：`目标地址,命令,寄存器[,值]`

- `2,W,10,42`：写 2 号 PLC 的 D10 = 42
- `2,R,10`：读 2 号 D10
- `2,V,10,41`：2 号回复 D10 = 41

实现：每台 PLC 属性 `BusAddress`（1-247，0=不参与）；`bus_out` 接下一台 `bus_in`；
发送队列按 (地址,寄存器) 合并，**每 50ms 一帧**（20Hz），值不变不发。

---

## 四、组件/物品清单

| 物品 identifier | 组件 | 作用 | 关键端口 |
|---|---|---|---|
| `programmablecontroller` | PLCComponent | 8进8出 PLC，IL/表达式双模式，总线 | signal_in1-8、signal_out1-8、bus_in/out |
| `firecontrolradar` | RadarComponent | 扫描半径内怪物，输出最近目标；舱内/名单目标进黑名单 | angle/distance/x/y/count/detected/name/blacklist/blacklist_name |
| `obstaclesonar` | ObstacleSonarComponent | 单射线测地形距离 | angle_in → distance/hit/x/y |
| `waypointmap` | WaypointMapComponent | 航点表，下一个/复位 | next/reset → x/y/index/count |
| `positionsensor` | PositionSensorComponent | 潜艇世界坐标 | x_out/y_out |

雷达属性：`Radius`、`MinAngle/MaxAngle`（扇区）、`KeepTarget`、`UseSubCenter`（默认 true，原点=船中心）、
`DetectMonsters/DetectHumans`、`ScanInterval`、`BlacklistInsideHulls/BlacklistOwnSubOnly/BlacklistNames`。

火控雷达黑名单（2026-12）：
- `BlacklistInsideHulls`（默认 true）：**舱内目标直接拉黑**。判定先看 `Character.Submarine`（`Ragdoll.FindHull` 每帧写入），
  再用 `Hull.FindHull(worldPos)?.Submarine` 兜底（有些 mod 生物 `canentersubmarine=false`，`Submarine` 字段永远是 null）。
  炮塔在外壳上，炮弹会先打中船壳，这类目标本来就不可能被直射命中；核弹/轨道炮的范围伤害不看视线，
  照样能杀掉它们，所以拉黑只影响“直接瞄准”，不影响已经打出去的核弹。舱内只剩黑名单目标时 `detected=0`、炮塔停火
  （要恢复对舱内开火就把 `BlacklistInsideHulls` 关掉）。
- `BlacklistOwnSubOnly`（默认 false）：只拉黑本艇舱内的；关掉就是任何潜艇舱内都拉黑。
- `BlacklistNames`：手动名单，逗号/分号分隔的子串，匹配 `Name` / `DisplayName` / `SpeciesName` / prefab identifier，
  例如 `terminalcell,白细胞`；写进物品属性，随存档保存。
- 目标在两次扫描之间钻回舱内（或被手动拉黑）时 `UpdateAim` 会立即松开，不会继续往船壳上打。
- 输出：`blacklist_out`（黑名单数量）、`blacklist_name_out`（前 4 类，`名字×N`，`/` 分隔）。
- 界面（选中雷达按 E）：勾选规则、看当前黑名单及原因（`舱内`/`名单`/`临时`/`本艇`）、编辑手动名单、
  “拉黑当前目标”（临时，只拉黑这一只，目标死亡/移除后自动清掉）。
- `DebugAim` 打开时 `aim_debug.txt` 每秒记一行 `[Radar] <船> blacklist=N [...]`。
- 旧字段 `IgnoreSameSub` 保留：等价于同时打开 `BlacklistInsideHulls` + `BlacklistOwnSubOnly`。

火控雷达瞄准（2026-12 修正）：
- **根因：角度符号反了。** 炮塔的 BarrelRotation 是“屏幕角”（0=右、90=下），
  等于 -atan2(dy, dx)（见 Turret.UpdateAutoOperate / IsPointingTowards / Controller.SecondaryUse）。
  雷达原来用 +atan2，所有炮塔都在瞄目标的上下镜像，所以怎么调都“差一点/不对”。
- angle_out 也改成 -atan2（0..360），否则 PLC 程序里那些按 RotationLimits 写的窗口
  （如 rail_torpedo.txt 的 341.5..145.96 = 炮塔 limit -18..146）对不上。
- 直接控制炮塔（AimTag，默认 turret）时，角度从**炮管转轴** Turret.GetTransformedBarrelWorldPosition() 算，不再用物品中心。
  这和游戏自己的潜望镜 Controller.SecondaryUse 完全一致；用物品中心会让近距目标偏 5–20°。
- 目标搜索仍按 ScanInterval（默认 0.1s），但**瞄准每帧更新**（AimEveryFrame），炮管不再 10Hz 一跳一跳。
- LeadTargets 按当前装填弹药的 LaunchImpulse / Mass 估算弹速并做提前量，公式同 Turret.CrewAIOperate。
- IgnoreManuallyOperated（默认 true）：有人用潜望镜操作该炮时雷达让开，不跟手动瞄准打架。
- TargetSwitchMargin（默认 0.2）：新目标要比当前目标近 20% 才换，避免两个怪距离接近时炮管来回甩。
- AimFrame 已废弃（角度是世界角）；AimOffsetDegrees / AimOffsetsByType 保留给特殊炮塔做校准。
- 注意：游戏加载的是 Windows/net8.0/ProgrammableController.dll；改完源码必须 build，否则跑的还是旧行为。

---

## 五、坑清单（踩过的）

1. 插件 DLL 缺 `AssemblyVersion/AssemblyCompany/AssemblyMetadata("GameVersion")` → `MissingMetadata`。
2. 游戏运行中无法覆盖 DLL（文件锁）→ 先关游戏。
3. 组件属性不显示在编辑器 → 少了 `[Editable]`。
4. 物品没有界面/选不中 → 构造函数里 `CanBeSelected = true`、`IsActive = true`。
5. `<GuiFrame>` 放错位置（必须放组件元素里，不是 Item 下）。
6. 端口显示名全一样 → 每个端口要独立的 `displayname` 本地化 tag。
7. 导航终端 `velocity_y_out` 是压载目标，直接当推力会在静息时输出 -86 之类的偏置（中立压载≠50% 时）。
8. 炮塔的 `RotationLimits` 是世界角度，程序里的扇区常数必须和它一致。
9. `Submarine.Rotation` 不存在（要朝向得用 `PhysicsBody.Rotation`，且符号需实测）。
10. 潜艇 `.sub` 是 gzip，直接 `cat` 是乱码。
11. PLC 的“存到文件/从文件读”看起来没反应：`PLCUI.Update` 每帧把 `statusText` 覆盖成编译状态，文件名框又是空的 → 失败提示一闪而过。已改为提示保留 6–8 秒、默认文件名 `program`、下方列出 `Programs/*.txt` 可直接点读。文件实际写在 `LocalMods/ProgrammableController/Programs/`。
12. PLC 输出是“电平/保持”语义：值为 1 时每帧重发（`SendOutput` 只对 0 去重）。触发类必须写电平，不能写一次性脉冲——轨道炮要靠持续的 `trigger_in` 维持充能，电磁炮也要持续触发才会连发。射速上限交给炮塔自己的 `reload`/充能；`Programs/*.txt` 已按这个改（鱼雷仍保留 1s 脉冲冷却）。
13. 火控雷达 `InfiniteAmmo`（默认 true）每 0.5s 克隆装弹器里现有的炮弹补满空槽；装弹器里必须至少还有一发才能知道型号。`InfiniteAmmoFilter` 默认 `railgun`，只在 identifier 含该子串的炮塔上生效。
14. 鱼雷（DLC `swarmlauncher`/`PropelledProjectile`）不跟踪：`PropelledProjectile` 只在 `turret.User != null || AutoOperate` 时才读 `LineDrawer.CurrentTargetPosition`，而 `LineDrawer` 又要求 `turret.User` 且 `StopAtCursor` 会拿使用者光标。雷达/PLC 现在给 `position_in`/`trigger_in` 带上同船船员 sender，并用反射把 `LineDrawer.StopAtCursor` 设为 false；如果鱼雷只打一发就停，检查 `InfiniteAmmoFilter`（默认 `railgun`，不含 `swarm`）。
15. 雷达给 `position_in` 带 sender 后，`turret.User` 会一直非空；`IgnoreManuallyOperated` 不能再拿 `turret.User != null` 判断“有人手动操作”，否则雷达第一帧后就会跳过自己控制的炮，炮塔/鱼雷停在第一次瞄准的角度。现在改为检查与炮塔相连的 `Controller.User`（真正的潜望镜使用者）。
16. 航点地图地形参考 workshop 3849591057（SeaChart Fixed）：`Level.Loaded` 私有 `cells`（反射）+ `Level.ExtraWalls` 静态墙，遍历 `VoronoiCell.Body.FixtureList` 的 `PolygonShape.Vertices` 生成三角形，`cell.Edges` 的 `GraphEdge.IsSolid` 生成边；坐标用 `ConvertUnits.ToDisplayUnits(body.GetWorldPoint(ToSimUnits(display)))`，bounds 从 `(0,min(BottomPos,0))`/`Level.Size` 起并并入所有点。实现在 `Source/LevelMap.cs`，渲染成 512px 纹理供 `WaypointMapComponent` 使用；bounds 裁到 `AbyssStart - 2000`，地图支持滚轮锚点缩放和右键拖动平移。
17. 航点地图输出坐标必须和定位器 `PositionSensorComponent` 对齐：X = `world.X * Physics.DisplayToRealWorldRatio`，Y = `Level.Loaded.GetRealWorldDepth(world.Y)`（向下为正）；不要直接输出地图的世界 display 坐标。平移用中键 `PlayerInput.MidButtonDown/Held`，右键会被物品界面拦截。
18. IL 现在支持 `MBW addr reg value`（三个操作数，K/D 均可，受 acc 控制），用于输出满时通过总线把模拟值交给另一台 PLC。压载示例：`LD M8000` + `MBW K2 K3 D30`；2 号 PLC `coilguns_bus.txt` 用 `out6 = d(3)` 输出到泵 `set_targetlevel`。泵的 `set_targetlevel` 是 -100..100 映射 0..100% 水量，不是 0..100。
19. 输入脉冲：`M8100..M8107` 对应输入1..8，每收到一次 `signal_inN` 信号就为 1 一个 PLC 扫描周期（即使信号值一直是 "1"）。导航终端的 CustomInterface 按钮只在点击时发一次 "1"、不会发 "0"，所以不能靠 X 的上升沿翻转；`program.txt` 用 `M8103`（输入4）翻转压载模式。
20. 武器总禁止：`rail_torpedo_bus.txt` 读输入4 `in4 >= 0.5` 为 `hold`，轨道炮/鱼雷的 `fireR`/`fireT` 都加 `&& !hold`，并用 `mbw(2,4,hold)` 通知 2 号 PLC；`coilguns_bus.txt` 用 `hold = d(4) >= 0.5` 把电磁炮 `fireC` 也关掉。D4 与压载 D3 不冲突。
21. 火控雷达会把钻到船里的怪（Thalamus 的终端细胞/白细胞等）当最近目标，炮管一直对着船壳打——这类目标
    `Character.Submarine` 非空（在某个舱室里），炮弹被船壳挡住。现在默认 `BlacklistInsideHulls` 把它们拉黑，
    雷达改打舱外目标（舱内只剩黑名单目标时 `detected=0`，PLC 不开火）。注意 `Hull.FindHull` 只认“舱室矩形”，
    卡在船壳夹层、不在任何舱室里的目标仍可能被选中；那种情况用 `BlacklistNames` 或界面“拉黑当前目标”兜底。
