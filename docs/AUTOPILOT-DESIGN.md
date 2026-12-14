# PLC 自动驾驶终端（SACS-NG）工程设计

> 工作名：**SACS-NG**（Sub Autonomous Control System, Next Gen）
> 目标：做一个**原生兼容 ProgrammableController** 的自动驾驶终端，UI 按线框图重做，不再受 Enhanced Autopilot 的“固定推力方向”模型限制。
> 关联文档：Enhanced Autopilot 逆向分析（内部文档，不随仓库发布）

---

## 0. 一句话方案

**自动驾驶终端只输出“期望速度/深度”给 PLC，不直接驱动推进器/水泵；PLC 继续负责矢量分配。控制器用“命令 → 船体运动”的黑盒模型做闭环和在线辨识，完全不假设喷口方向固定。**

---

## 1. 目标 / 非目标

### 目标（v1）

- 新物品 **自动驾驶终端**（或新组件），独立于原版导航终端，不 Harmony 劫持 vanilla UI。
- 与 PLC 的信号契约：输出 `velocity_x/y`、`depth_target`、`mode`；输入实际速度/深度/声纳/定位器。
- 手动/自动无扰切换：手动时透传 helm 指令，自动时接管速度/深度。
- 控制：速度环 + 位置/航向环 + 深度环；在线辨识；安全包络。
- UI：按线框图（左侧声纳大圆、右上手动/自动与声纳控制、右侧下潜速度/速度/深度、底部 SACS 状态、左下列表）。
- 单机优先；服务端权威架构预留多人。

### 非目标（v1 不做）

- 不重写 Enhanced Autopilot 的任务/停靠/破冰/战斗全套；这些按需后续接。
- 不要求“必须原版导航终端”；我们的终端可以独立放置。
- 不接管原版 `Steering.UpdateAutoPilot`；通过信号层与 PLC 协作。
- 不做“每台引擎固定方向”的标定。

---

## 1.1 已确认（2026-12-14）

| 项 | 决定 |
|---|---|
| 物品 | **新物品** `autopilotterminal`（不劫持原版导航终端） |
| 贴图 | 原版 `CommandDevices.png`（`400,0,288,240` 或 `0,0,384,304`），不依赖 DLC |
| 当前输入 | PLC 的 `in2` 静止 = **0**，是**指针 Y**；vanilla `velocity_y_out`（压载目标）不参与这个输入 |
| 信号契约 | `vx_out`/`vy_out` 指针向量，静止 0，模长 ≤100；中性/压载由 PLC 算 |
| 声纳 | 复用 vanilla `Sonar.sonarView`/`sonarControl` |
| 权限 | 默认船员不限制（`Crew`），可配置 |

---

## 2. 为什么重写

| 问题 | Enhanced Autopilot | 我们的做法 |
|---|---|---|
| 控制路径经过 PLC | 被标记 Nonstandard，判 `Incompatible` | PLC 是**一等公民**，信号契约显式 |
| 校准对执行器 | 要求每台引擎方向固定（约 1° 容差） | 只测船体速度/深度，不关心喷口角 |
| 矢量分配 | 不理解 `position_in` 转向 | PLC 自己算，终端只发速度 |
| UI | 劫持原版终端，重排原版控件 | 独立终端物品/组件，自己的窗口 |
| 版本耦合 | Harmony 精确签名，游戏更新易失效 | 只依赖稳定的信号/物品 API |

---

## 3. 总体架构

```text
┌────────────────────────────── 客户端 ──────────────────────────────┐
│  AutopilotTerminalUI (GUI)                                          │
│    ├─ 声纳视图 / 航点 / 状态 / 告警                                  │
│    └─ 手动/自动、深度/速度输入、模式按钮                             │
│                          │ 请求（模式/目标/设置）                    │
│                          ▼                                          │
│  AutopilotNetwork (client) ──────────────► 服务端                   │
└─────────────────────────────────────────────────────────────────────┘
┌────────────────────────────── 服务端 ──────────────────────────────┐
│  AutopilotComponent（ItemComponent，权威）                          │
│    ├─ ModeState（Off/Standby/Manual/Assist/Auto/Calibration/Fault）  │
│    ├─ Controller（速度环/深度环/限幅/看门狗）                        │
│    ├─ PlantModel（RLS 在线辨识 + 校准持久化）                        │
│    ├─ Safety（深度/速度/声纳/碰撞/断电/手动接管）                    │
│    └─ SignalIO（写 PLC 输入；读传感器/导航/声纳）                    │
│                          │ 信号                                       │
│                          ▼                                          │
│  ProgrammableController（PLC）：in1 = vx；in3 = ballast；in2 = 可选 vy  │
│    └─ optimal4 / 自定义程序：set_force + position_in → 推进器/泵      │
└─────────────────────────────────────────────────────────────────────┘
```

### 3.1 模块划分

| 模块 | 职责 | 是否依赖游戏 |
|---|---|---|
| `Control/` | 纯 C# 控制器、RLS、限幅、状态机 | 否（可单测） |
| `AutopilotComponent` | 每帧 tick、信号读写、模式切换 | 是 |
| `Navigation/` | 航点/路线/目标（可先用简单直线） | 部分 |
| `UI/` | 终端窗口、声纳绘制、控件 | 是 |
| `Network/` | 请求/状态同步、权威校验 | 是 |
| `Storage/` | 设置、校准 JSON、日志 | 是 |

**关键原则**：`Control/` 不引用 `Barotrauma`，用 `System.Numerics.Vector2`，方便离线仿真和单测。

### 3.2 物品形态（已确定：新物品）

- 新物品 `autopilotterminal`（“自动驾驶终端”），带 4 进 4 出或 8 进 8 出；接在导航终端和 PLC 之间。
- 原版导航终端仍可手动驾驶；终端输出速度/压载指令，经信号层或继电器与 PLC 输入切换。
- **贴图**：复用原版 `Content/Items/Command/CommandDevices.png` 的控制台区域（同为原版素材，不依赖 DLC）：
  - 方案 1：`sourcerect="400,0,288,240"`（另一台控制台，和导航终端区分开）；
  - 方案 2：`sourcerect="0,0,384,304"`（和导航终端同款，靠界面/指示灯区分）。
  - 可叠加 `NavUI.png` 的小屏幕/指示灯；最终按实机预览选一个。
- 不引入自定义美术资源；DLC 内容包下同样用原版素材，风格一致。

---

## 4. 与 PLC 的信号契约

### 4.1 信号表（默认，可配置）

先澄清原版导航终端的输出（`Steering.Update`）：

| 输出 | 实际含义 |
|---|---|
| `velocity_x_out` | 水平目标 `TargetVelocity.X`（受 `FlippedX` 翻转）；原版引擎把它当**前进/后退油门**（`set_force`），约 -100..100 |
| `velocity_y_out` | **压载目标**，不是垂直速度：`lerp((neutralBallast*100-50)*2, -100*sign(TargetVelocity.Y), abs(TargetVelocity.Y)/100)` |
| `current_velocity_x/y` | **世界**速度（display×3.6，y 取反）；和 `velocity_x_out` 不是同一帧 |
| `current_position_x/y` | 世界 X / 深度 |

你们的方案：**PLC 自己算准确的中性值，船静止时输出 0；终端只输出指针向量（x,y，模长 ≤100）**。契约因此改成：

| 方向 | 端口 | 类型 | 范围 | 含义 |
|---|---|---|---|---|
| 终端 → PLC | `vx_out` | 模拟 | -100..100 | 指针 X（水平） |
| 终端 → PLC | `vy_out` | 模拟 | -100..100 | 指针 Y（垂直） |
| 终端 → PLC | `mode_out` | 开关 | 0/1 | 0=手动透传，1=自动接管 |
| 终端 → PLC | `estop_out` | 开关 | 0/1 | 故障/急停 |
| PLC → 终端 | `depth_in` | 模拟 | 深度 | 当前深度（可接 `current_position_y`） |
| 终端 ← 导航终端 | `current_velocity_x/y` | 模拟 | — | 实际速度反馈 |
| 终端 ← 定位器 | `position_x/y` | 模拟 | 世界坐标 | 定位器 |
| 终端 ← 声纳 | `sonar_*` | — | — | 最近目标/距离/角度（可选） |

- **静止时 `vx_out = vy_out = 0`**；PLC 用自己算的中性值保持压载/姿态，不需要终端给 `ballast_out`。
- `vy_out` 是**指针 Y**，由 PLC 程序映射到泵/垂直推进器；不是导航终端的 `velocity_y_out`（那是压载目标，静止时 ≈ -93.62）。
- 向量模长 ≤100：`sqrt(vx²+vy²) ≤ 100`；斜向按比例缩放，或由 PLC 限幅。
- 传输方式：直接信号线或 WiFi 都行，PLC 只认这两个输入。

> **已确认**：当前 `in2` 静止 = 0，是指针 Y；`optimal4` 的 2D 指针契约成立。vanilla `velocity_y_out`（静止 ≈ -93.62）不参与这个输入。

> 为什么不让终端直接驱动引擎：`optimal4` 需要同时算 4 个 `set_force` 和 4 个 `position_in`；终端只发 2 个指针量，PLC 继续负责它擅长的部分，二者解耦。

### 4.2 手动/自动切换

1. **信号层**（推荐）：终端 `mode_out` 接 PLC 的某个输入；PLC 程序里 `if (mode == 0) { 用导航终端 } else { 用终端 vx/vy }`。两边的 vy 都应是**指针向量**的垂直分量；vanilla 导航终端的 `velocity_y_out` 是压载目标，不能直接当 vy。
2. **继电器层**：导航终端和自动驾驶终端的输出各接一个继电器，PLC 输入前二选一；终端控制继电器。
3. **物品层**：终端直接读写 PLC 的 `Program`/`D` 寄存器（不推荐，耦合太深）。

v1 采用 **方式 1 + 可选的 2**。

### 4.3 总线（可选）

```text
mbw(plcAddr, 10, vx)   // D10 = vx
mbw(plcAddr, 11, vy)   // D11 = vy
// 中性/压载由 PLC 程序自己算，不再由终端发 ballast
```

终端通过 `bus_out` 接 PLC 的 `bus_in`；PLC 程序里把 D10–D12 映射到推进/压载。**v1 默认走直接信号，总线作为可选。**

---

## 5. 控制算法

### 5.1 状态机

```text
Off ──enable──► Standby ──manual──► Manual
                    │                  │
                    ├──assist─────────► Assist（航向/深度保持）
                    ├──auto───────────► Auto（航点/目标）
                    ├──calibrate──────► Calibration
                    └──fault──────────► Fault（切断输出，保持中立）
```

### 5.2 被控对象模型（黑盒）

```text
v_dot = A·v + B·u + c + d(t)
h_dot = k_b·u_b + d_h(t)
```

- `v = (vx, vy)` 船体速度；`u = (vx_cmd, vy_cmd)` PLC 接收的速度指令；
- `A` 阻尼，`B` 控制增益（2×2），`c` 偏置（海流/中性浮力），`d` 扰动；
- `h` 深度，`u_b` 压载指令，`k_b` 泵速率。

**在线辨识**：RLS 估计 `B`、`A` 对角项、`c`：

- 只在 |u| 足够大、无碰撞、无强海流事件时采样；
- 遗忘因子 0.98–0.995；
- 新数据残差超阈值 → 标记 `Stale`，降级到保守增益；
- 不估计“每个喷口方向”，只估计整船响应。

### 5.3 速度/位置控制

```text
v_des = clamp(Kp_pos·(p_target - p) + v_feedforward, v_min, v_max)
a_des = v_dot_des + Kp_v·(v_des - v) + Ki_v·∫(v_des - v)
u = B⁻¹·(a_des - A·v - c)      // 伪逆；B 病态时降级到对角增益
u = rate_limit(clamp(u, -100, 100), max_delta_per_tick)
```

- 死区补偿：`|u| < deadband` 时置 0 或加偏置；
- 抗积分饱和：输出饱和时停止积分；
- 前馈：航点直线段梯形速度规划，转弯段降速；
- 观测器：速度用物理体速度低通，深度用定位器。

### 5.4 深度/压载（PLC 主导）

```text
e_h = h_target - h
vy = clamp(Kp_h·e_h + Kd_h·h_dot, -100, 100)   // 终端只输出这个
```

- 终端只输出 `vy`（垂直指针）；**中性值/压载映射由 PLC 程序负责**（中性压载、泵 `set_targetlevel`、垂直推进器都归 PLC）。
- `vy = 0` 时交给 PLC 的中性逻辑保持；`vy ≠ 0` 时 PLC 决定是加/减压载还是推垂直推进器。
- 死区/回差建议在 PLC 里做（它知道泵的特性）；终端只做限幅。
- 断电/低电：`vy` 归 0，PLC 回中性。

### 5.5 校准流程（黑盒）

1. **静态**：记录 10 秒自然漂移，估计 `c`/阻尼。
2. **纵向**：安全水域给 ±20、±40 速度阶跃，拟合 `B` 第一列。
3. **横向/垂向**：小阶跃（若 PLC 支持）。
4. **压载**：±10% 目标水位阶跃，记录深度速率/死区。
5. **验证**：未参与拟合的阶跃预测残差 < 阈值才保存；否则保留旧校准并提示。
6. **安全**：校准期间限速/限深、禁武器、禁停靠，手动输入立即中断。

> 和 Enhanced Autopilot 的区别：它要求“每台引擎方向固定”，我们只要求“船体速度可测”；喷口怎么转是 PLC 的事。

### 5.6 安全 / 故障

| 条件 | 动作 |
|---|---|
| 深度 > `MaxDepth` / < `MinDepth` | 切 Fault，压载回中立 |
| 速度 > `MaxSpeed` | 限幅；持续 3s 切 Fault |
| 声纳最近障碍 < `StopDistance` | 速度归零，切 Assist/Standby |
| 碰撞/触底 | 切 Fault，记录 |
| 断电/低电 | 切 Off，输出 0 |
| 手动输入（helm/潜望镜） | 立即让位（Manual/Standby） |
| 网络超时/服务端失联 | 客户端只显示；服务端继续，恢复后同步 |
| 看门狗 | 服务端 tick 超时 → 输出 0 |

---

## 6. 终端 UI（按线框图）

### 6.1 线框图

```text
┌─────────────────────────────────────────────────────────────────────┐
│                              UI 框架                                │
│  ┌───────────────────────┐  ┌────────────────────────────────────┐  │
│  │                       │  │  手动驾驶        自动驾驶          │  │
│  │                       │  │  被动声纳        主动声纳  [缩放]  │  │
│  │      声纳大圆          │  │  定向声纳        矿物扫描仪        │  │
│  │   （船/目标/航点）      │  │                                    │  │
│  │                       │  │  下潜速度 [__]  速度 [__]  深度 [__]│  │
│  │                       │  ├────────────────────────────────────┤  │
│  │                       │  │  SACS                              │  │
│  │                       │  │  状态 / 模式 / 目标 / 告警 / 日志   │  │
│  └───────────────────────┘  │                                    │  │
│  ┌───────────────────────┐  │                                    │  │
│  │ 列表（告警/航点/任务）  │  │                                    │  │
│  └───────────────────────┘  └────────────────────────────────────┘  │
└─────────────────────────────────────────────────────────────────────┘
```

> 线框图源文件：[docs/UI.svg](UI.svg)、[docs/UI.dwg](UI.dwg)。

### 6.2 布局

| 区域 | 相对位置 | 内容 |
|---|---|---|
| 声纳 | 左 0–40%，上 0–75% | 圆形声纳视图：船、目标、航点、路线、缩放 |
| 顶部控制 | 右 45–100%，上 0–40% | 手动/自动、被动/主动声纳、缩放输入、定向声纳、矿物扫描仪 |
| 遥测 | 右 85–100%，上 10–40% | 下潜速度、速度、深度（输入/读数） |
| SACS 面板 | 右 45–100%，上 40–100% | 模式、目标、状态、告警、日志、按钮 |
| 左下列表 | 左 0–22%，下 0–25% | 告警/航点/任务列表 |

> 布局用纯函数 `TerminalLayout.Calculate(screenW, screenH, ...)`，输出各面板矩形；窗口可拖动/折叠；字号跟随 `GUI.IntScale`。

### 6.3 控件

- **手动驾驶 / 自动驾驶**：大按钮，当前模式高亮；切 Auto 需要满足安全条件（有电、有传感器、无 Fault）。
- **被动声纳 / 主动声纳**：切换声纳模式（写 vanilla `Sonar.CurrentMode` 或自己的视图）。
- **缩放**：输入框 + 滚轮；限制 0.5×–4×。
- **定向声纳 / 矿物扫描仪**：开关/模式按钮（若声纳组件支持）。
- **下潜速度 / 速度 / 深度**：自动模式下可编辑目标；手动模式只读；Enter 应用，Esc 取消。
- **SACS 面板**：当前模式、目标、ETA、压载、告警列表、日志（最近 20 条）、[校准]、[停止]。
- **左下列表**：告警、航点、任务（可点击选择）。

### 6.4 视觉/本地化

- 深色 + 青绿/琥珀告警；颜色可配置。
- 中文用 general 字体，数字用等宽。
- 所有 UI 字符串走 `Texts/{English,SimplifiedChinese}.xml`，不要硬编码。
- 声纳**复用**原版：打开终端时把同潜艇 `Sonar` 的 `sonarView`/`sonarControl` 重挂到本窗口（参考 Enhanced Autopilot 的做法），关闭时还原；找不到 `Sonar` 时回退到自绘圆。

---

## 7. 数据 / 持久化

| 数据 | 路径 | 内容 |
|---|---|---|
| 设置 | `ModConfigs/PLCAutopilot/Settings.xml` | 端口映射（vx/vy/mode）、限速/限深、颜色、语言、校准开关 |
| 校准 | `ModConfigs/PLCAutopilot/Calibration-<subName>.json` | `A/B/c/k_b`、时间戳、指纹（接线/程序哈希） |
| 日志 | `ModData/PLCAutopilot/Logs/*.csv` | 时间、模式、v、h、u、告警 |
| 航点 | 复用 `WaypointMapComponent` 或终端自己的列表 | v1 先简单直线 |

**指纹**：记录 PLC `Program` 的哈希 + 接线指纹；程序改了 → 校准标记 `Stale`，提示重校。

---

## 8. 多人 / 权限

- **服务端权威**：控制器只在服务端跑；客户端 UI 发请求（模式、目标、参数）。
- **网络**：
  - 客户端 → 服务端：`SetMode`、`SetTarget`、`RequestCalibration`、`Cancel`；
  - 服务端 → 客户端：`StateSnapshot`（5–10Hz：模式、v、h、目标、告警）、`CalibrationState`；
  - 用 `INetSerializable`/`IServerSerializable` 或 LuaCs 网络；带 revision/防抖。
- **权限**：默认**不限制船员**（`AutoPermission = Crew`）；设置里可改为 `Officers`/`Captain`/`Whitelist`；服务端校验。
- **失联**：服务端继续按最后目标跑（或按设置切 Standby）；客户端恢复后拉快照。

---

## 9. 代码结构

```text
Source/
├─ AutopilotComponent.cs        // ItemComponent：tick、信号、模式
├─ AutopilotTerminalUI.cs       // 终端窗口
├─ Control/
│  ├─ Controller.cs             // 速度/深度环
│  ├─ PlantModel.cs             // RLS/模型
│  ├─ Calibration.cs            // 校准流程
│  ├─ Limits.cs                 // 限幅/死区/速率
│  └─ Safety.cs                 // 故障表
├─ Navigation/
│  ├─ Route.cs                  // 航点/直线/到达
│  └─ Waypoints.cs
├─ Network/
│  ├─ AutopilotNetwork.cs
│  └─ Messages.cs
├─ Storage/
│  ├─ Settings.cs
│  └─ CalibrationStore.cs
└─ UI/
   ├─ SonarView.cs
   ├─ Layout.cs
   └─ Controls.cs
Content/
├─ Autopilot.xml                // 物品定义 + GuiFrame
└─ Texts/...
```

`Control/` 用纯 C# + `System.Numerics.Vector2`，可直接单测；`AutopilotComponent` 只做适配。

---

## 10. 测试计划

1. **单元测试**（无游戏）：
   - 一阶/二阶被控对象 + 控制器收敛；
   - 饱和/积分饱和/死区/速率限制；
   - RLS 在噪声/阶跃下的收敛；
   - 故障注入（超深/超速/碰撞/断网）。
2. **离线仿真**：2D 船体 + 简化 PLC 分配（`u → 加速度`），跑航点/深度阶跃，记录超调/稳态误差。
3. **游戏内沙盒**：空水域校准、航点、深度保持、手动接管、断电。
4. **多人**：主机/客户端权限、快照延迟、失联恢复。
5. **回归**：每次改 PLC 程序/接线，校准指纹失效逻辑。

---

## 11. 里程碑

| 阶段 | 内容 | 验收 |
|---|---|---|
| M0 | 信号契约 + 手动/自动切换 + 简单 P 控制 | 终端能把 vx/vy（指针向量）发给 PLC，手动/自动可切 |
| M1 | 速度/深度 PI + 限幅/安全 | 空水域定深/定速不振荡 |
| M2 | UI 线框图 + 声纳 + 遥测 | 终端可看/可点，布局接近线框图 |
| M3 | RLS 辨识 + 校准流程 + 持久化 | 换船/改程序后能重校，残差达标 |
| M4 | 航点/路线 + 到达/降速 | 能按航点跑直线/转弯 |
| M5 | 多人 + 日志/回放 | 客户端请求、服务端权威、失联恢复 |
| M6（可选） | 停靠/破冰/任务 | 按需 |

---

## 12. 与 Enhanced Autopilot 的功能对照

| 功能 | Enhanced Autopilot | SACS-NG v1 |
|---|---|---|
| 终端 | 劫持原版 Steering | 新物品（已定） |
| 手动/自动 | 有 | 有 |
| 速度/深度保持 | 有 | 有 |
| 航点/任务 | 有（完整） | v1 先航点，任务后续 |
| 停靠/破冰/战斗 | 有 | 不做（后续） |
| 控制模型 | 每引擎固定方向 + 曲线 | 船体黑盒 + RLS |
| PLC 兼容 | 不兼容 | 原生 |
| 多人 | 有 | v1 服务端权威，后续完善 |
| 校准 | 固定方向试验 | 黑盒阶跃，不碰喷口 |

---

## 13. 开放问题

1. `vx` 用世界坐标还是船体局部？当前 PLC 程序按哪个坐标系写的？（`velocity_x_out` 是 `TargetVelocity.X`，是导航终端的水平目标/油门，不是世界速度向量；`current_velocity_x` 才是世界速度。需要确认 `program.txt` 期望的帧。）
2. **手动模式的指针源**：`in2` 已确认是指针 Y（0），但具体是哪个组件/信号链产生的（自定义终端/路径导航2代/WiFi/状态监控）需要记录；新终端接管后，手动模式仍走现有指针源，PLC 用 `mode` 输入切换。
3. 手动/自动切换：PLC 用 `mode` 输入（信号层）还是继电器切换？v1 倾向信号层。
4. 校准的安全区域/深度/速度阈值，是否要船长确认？
5. 多人：失联时“继续跑”还是“Standby”？
6. 是否需要兼容 Enhanced Autopilot 的 `velocity_x_out/y_out` 语义（便于替换）？

---

## 14. 参考

- Enhanced Autopilot 逆向分析（内部文档）
- 游戏侧：`Barotrauma.Items.Components.Steering`、`Engine`、`Pump`、`Sonar`、`Turret`
- 我们的 PLC 程序：`Programs/optimal4.txt`、`program.txt`、`rail_torpedo_bus.txt`
