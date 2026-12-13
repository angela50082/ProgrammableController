# 创意工坊发布说明（维护者）

**已发布**：<https://steamcommunity.com/sharedfiles/filedetails/?id=3855612903>（ID `3855612903`，Visibility=Public）

> `dist/ProgrammableController/filelist.xml` 已带 `steamworkshopid="3855612903"`。`package-release.cmd stage` 会把它一起镜像到 `LocalMods/ProgrammableControllerRelease`；
> **不要删掉这个属性**，否则游戏会以为是新项目、再建一个创意工坊条目。
> 以后更新：改 `modversion` → 关游戏 → `package-release.cmd stage` → Publish → Update。

## 发布前

1. **关掉游戏**（否则 `Windows/net8.0/ProgrammableController.dll` 被占用）。
2. 运行：

   ```bat
   package-release.cmd stage
   ```

   它会：
   - 构建 Release；
   - 同步 DLL / deps 到 `dist/ProgrammableController/Windows/net8.0`；
   - 把整个 `dist/ProgrammableController` 镜像到 `LocalMods/ProgrammableControllerRelease`。

3. 确认发布包内容只有：
   ```
   filelist.xml
   Content/PLC.xml              （只有 programmablecontroller + firecontrolradar）
   Content/PluginInfo.xml
   Content/Texts/{English,SimplifiedChinese}.xml
   Windows/net8.0/ProgrammableController.dll
   Windows/net8.0/ProgrammableController.deps.json
   Programs/*.txt
   README.md / LICENSE / preview.png
   ```

## 在游戏里发布

1. 启动游戏 → 主菜单 **Mods** → **Publish** 标签。
2. 选择 **Programmable Controller (Release)**（不要选开发版 `Programmable Controller`）。
3. 填写：
   - **Title**：`可编程控制器 (Programmable Controller)`
   - **Description**：见下面“描述文案”。
   - **Version**：`0.2.0`
   - **Tags**：`item`、`gameplay mechanics`、`equipment`（可按需加 `client-side` / `server-side`）
   - **Preview image**：`dist/ProgrammableController/preview.png`（<1 MB，512×512）
   - **Visibility**：Public
4. 点 **Publish**，等待 Steam 上传 + 重新下载安装完成。
5. 发布后把创意工坊链接补到根目录 `README.md`。

> 发布流程会把整个包目录打包上传，所以务必从 `dist/ProgrammableController`（或它镜像到的 `LocalMods/ProgrammableControllerRelease`）发布，不要从开发目录发布（里面含 `Source/`、`obj/`、其他实验物品）。

> 发布包与开发版是两个内容包，物品 identifier 相同：**不要同时启用**。开发版给你自己的潜艇用（含实验组件），发布版用于创意工坊。

## 描述文案（中文）

```
可编程控制器 (Programmable Controller)

给潜渊症加一台工业 PLC 和一套火控雷达。

■ 可编程控制器
· 8 进 8 出，输出为保持/电平原语，适合持续触发炮塔
· 两种程序：表达式语言（a = in1 * 2; if (...) {...}）和旧指令表（LD/OUT/MOV/TON/CTU/MBW…）
· D0–D31 寄存器、M0–M63、T/C、模拟输入 D100–D107
· 20Hz 总线，多台 PLC 级联（BusAddress 1–247）
· 游戏内窗口编辑/监视/存取程序，程序随潜艇存档

■ 火控雷达
· 扇区扫描，输出最近目标的方位角/距离/相对坐标
· 直接接管同船 turret 炮塔：炮管转轴瞄准、每帧更新、按弹药初速做提前量、手动潜望镜让位
· 无限弹药（克隆装弹器里的同型炮弹）
· 黑名单：舱内目标（船壳挡住打不到）、按名字/种类、临时单体；输出 blacklist_out / blacklist_name_out

■ 注意
· 发布版只含 PLC + 火控雷达；航点地图/避障声呐/定位器还在开发中，不在本版本。
· 含 C# 程序集，首次加载时游戏会询问是否允许。
· 多人下程序文本/黑名单的运行时修改不做服务器同步（随存档保存）。
· 不与 SACS / Enhanced Autopilot 的控制分析兼容（喷口转向 vs 固定方向模型）。
```

## 更新发布

1. 改版本号：`Source/AssemblyInfo.cs`、`dist/ProgrammableController/filelist.xml`（`modversion`）。
2. 关游戏 → `package-release.cmd stage`。
3. Mods → Publish → 选同一个本地包（已带 Workshop ID）→ **Update**，填 Change note。
