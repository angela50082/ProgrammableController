# 可编程控制器 (Programmable Controller) v0.2

Barotrauma 1.15 的 8 进 8 出 PLC。程序用小型指令表（IL）编写，存在物品上，随潜艇存档。

## 安装 / 测试

1. 关掉游戏，运行 Source/build.cmd（或 cd Source && dotnet build）。
2. 启用本 mod，编辑器里搜“可编程控制器”，接线：signal_in1..8 / signal_out1..8。
3. 地上按 E 选中打开界面。

## 语言（v0.3）

程序是表达式语言（旧指令表仍兼容，按第一行的助记符自动识别）：

    vx = in1;
    vy = in2;
    if (vx > 10) { out1 = 1; } else { out1 = 0; }

- 输入 `in1`-`in8`，输出 `out1`-`out8`
- 变量跨扫描保持（可做积分/计数）
- 运算符 `+ - * / %`、比较 `< > <= >= == !=`、逻辑 `&& || !`
- 函数 `sin cos tan asin acos atan atan2 sqrt abs min max floor ceil round clamp pow sign`（角度制）

## 指令表（旧版，仍可用）


每行一条指令，也可以用分号分隔；// 或 # 开头是注释。

- LD/LDI/AND/ANI/OR/ORI 位：触点
- LD>/LD</LD>=/LD<=/LD=/LD!= a b：比较触点（AND/OR 同理）
- OUT 位 / SET 位 / RST 位
- TON T# K#：通电延时，K 的单位 0.1 秒；CTU C# K#：计数器
- MOV 源 目标；ADD/SUB/MUL/DIV 源1 源2 目标
- SQRT 源 目标；ATAN2 y x 目标（角度，度）
- AOUT 1-8 源：把数值送到模拟输出（会一直保持到下次写入）
- MBW 地址 寄存器 值：通过总线写远端 PLC（地址/寄存器/值均可 K 或 D；前面要有 `LD M8000` 之类的条件）

软元件：X0-X7 输入触点、Y0-Y7 输出触点、M0-M63、T0-T15、C0-C15、D0-D31。
模拟输入：D100-D107 对应 signal_in1..8 的原始数值。
特殊位：M8000 常 ON、M8013 1 秒脉冲、M8100-M8107 对应输入 1-8 的“每收到一次信号”单扫描脉冲（导航终端按钮只发 1 不发 0 时用它翻转）。

数据指令只有在前面的逻辑为真时才执行，所以常开的写法是：

  LD M8000
  ADD D0 K1 D0

## 示例：四喷口等离子推进器矢量控制（最优版）

接线（发动机编号：1=左上、2=右上、3=右下、4=左下）：

- 导航终端 velocity_x_out → signal_in1
- 导航终端 velocity_y_out → signal_in2
- signal_out1/2 → 1 号喷口 set_force / position_in
- signal_out3/4 → 2 号喷口 set_force / position_in
- signal_out5/6 → 3 号喷口 set_force / position_in
- signal_out7/8 → 4 号喷口 set_force / position_in

程序见 optimal4.txt（约 100 行）。盲区常数按四个喷口实际的 RotationLimits 写：
0.5-89.9（左下被挡）、90.4-179.9（右下）、180.5-269.8（右上）、270.7-360（左上）。

说明：
- 每台推力直接等于 |v|（set_force 会自己夹到 0-100）。
- 被挡那台打到盲区边，另外三台反向偏 eps = asin(sin(delta)/3)，垂直分量抵消，合力最大。
- 如果改了喷口角度范围，改对应两行的 K 常数即可。

## 压载控制（program.txt）

- 输入 4 每收到一次信号，在“最大下潜（压载舱灌满）”和“中性”之间切换；默认中性。导航终端按钮只发 "1" 不发 "0"，所以程序用 `M8103`（输入4单扫描脉冲），不是 `X3` 的上升沿。
- 主 PLC 输出端子已满，所以用 IL 的 `MBW` 指令把目标水位写到 **2 号 PLC 的 D3**：
  ```asm
  LD M8000
  MBW K2 K3 D30
  ```
- 2 号 PLC 的程序（`coilguns_bus.txt`）末尾用 `out6 = d(3);` 把目标值送到泵的 `set_targetlevel`（或内存组件输入）。`out6` 空闲；如果被占用，改成 out7/out8。
- 泵的 `set_targetlevel` 输入范围是 **-100..100**，对应 **0..100% 水量**：
  - 最大下潜：`+100`（100%）
  - 659,200 可变舱单独控制、195,840 固定舱已满：中性目标 3.19% → `-93.62`
  - 如果泵读的是固定舱+可变舱的连通总水量：中性 25.36% → `-49.28`
- 2 号 PLC 的 `D3` 为 0 时按 `-93.62` 兜底，避免还没收到总线时泵跑到 50%。

## 武器总禁止

武器 PLC 的**输入 4** 持续高电平（`in4 >= 0.5`）时：

- 轨道炮、鱼雷：`fireR` / `fireT` 置 0；
- 通过总线 `mbw(2, 4, hold)` 通知 2 号 PLC；
- 2 号 PLC 的 `coilguns_bus.txt` 用 `hold = d(4) >= 0.5` 关闭电磁炮 `fireC`；
- 压载目标仍走 D3，不受影响。

## 航点地图地形

航点地图现在会显示当前关卡的真实静态地形，而不是一个空框。数据来源与 workshop 模组 **SeaChart Fixed（3849591057）** 相同：

- `Level.Loaded` 的私有 `cells`（反射读取）→ `VoronoiCell.Body` 的 `PolygonShape` 三角形；
- `Level.ExtraWalls` 里的静态墙 → 同样的三角形；
- `VoronoiCell.Edges` 的 `GraphEdge.IsSolid` 实体边 → 轮廓线；
- 坐标是 `ConvertUnits.ToDisplayUnits(body.GetWorldPoint(...))` 的世界坐标，Y 轴向上；地图绘制时翻转 Y。

地图在第一次打开时生成一张 512px 纹理（水面 + 岩石填充 + 岸线），之后只缩放绘制；航点和标记用同一套世界坐标换算。点击添加的航点输出 `x_out/y_out` 也是世界坐标。

- 深渊默认裁到 `AbyssStart - 2000`（保留深渊顶往下 2000 单位，避免地图被拉成长条）。
- 地图上滚轮以鼠标位置为锚点缩放（0.5×–10× 适配比例）。
- **中键**按住拖动平移（右键会被物品界面吃掉）；中键不好用时可 **Shift+左键**拖动；左键点击加航点。
- `x_out/y_out` 和定位器一致：X = 世界 X × `Physics.DisplayToRealWorldRatio`，Y = `Level.GetRealWorldDepth(世界 Y)`（向下为正的深度）。

## 窗口 / 无限弹药

- PLC 窗口默认加大到 900×580（相对 0.62×0.72）；顶栏中间的 `≡` 按住可以拖动整个窗口。
- 火控雷达的 `InfiniteAmmo`（默认开）每 0.5 秒把装弹器补满，效果就是炮弹不消耗；
  `InfiniteAmmoFilter` 默认 `railgun`，只给 identifier 里含 "railgun" 的炮塔补弹。
  不想用就在雷达物品属性里取消 `InfiniteAmmo`。

## 火控雷达黑名单（v0.4）

炮塔在外壳上，炮弹会先打在船壳上，所以**钻到船里的怪根本打不到**（Thalamus 的终端细胞、白细胞之类）。
雷达现在自带黑名单：

- 默认 `BlacklistInsideHulls=true`：在任意潜艇舱室里的目标直接忽略（`BlacklistOwnSubOnly` 可改成只算本艇）。
  判定用 `Character.Submarine`，再用 `Hull.FindHull()` 按位置兜底。
- `BlacklistNames`：手动名单，逗号分隔的子串，匹配名字/种类/identifier，例如 `terminalcell,白细胞`。
- 黑名单目标不会成为当前目标、也不会被瞄准；舱内只剩黑名单目标时 `detected=0`，PLC 不开火。
- 它们被击杀靠的是轨道炮核弹头的**范围伤害**（不看视线），所以拉黑只影响“直接瞄准”，已经打出去的核弹照样能炸到它们。
  注意：舱内只剩黑名单目标时雷达输出 `detected=0`、炮塔停火——这时要么等舱外目标出现（核弹的范围伤害顺带覆盖），
  要么在界面里临时关掉“拉黑舱内目标”。
- 输出：`blacklist_out`（数量）、`blacklist_name_out`（前 4 类 `名字×N`）。
- 选中雷达按 E 打开界面：可勾规则、看黑名单及原因、编辑名单、把当前目标单独拉黑（临时）。

## 输出语义（v0.3）

- `out1`-`out8` 是**电平**：程序里写 `out1 = 1` 时，PLC 每帧都会重发 `"1"`（保持）；
  写 `out1 = 0` 时只在从 1 变 0 的那一帧发一次。
- 开火请写“有目标就保持 1”，不要用一次性脉冲：
  轨道炮需要持续的 `trigger_in` 才能充能，电磁炮也要持续触发才会连发。
  实际射速由炮塔自己的 `reload` / 充能时间决定。
- 鱼雷发射器保留“脉冲 + 1 秒冷却”，避免持续倾泻。

## 已知限制（v0.2）

- 选中：鼠标拖动或 Shift+方向键；Ctrl+A/C/V/X 全选/复制/粘贴/剪切（系统剪贴板）。
- 没有 IME，程序只能敲 ASCII。
- “写入当前潜艇”只改本地 Program，多人同步还没接。
- 没有电源/耐久逻辑。
- 输出口要么当开关量（Y），要么当模拟量（AOUT），不要混用同一个口。
