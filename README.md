# ZodiacBuddy Reborn CN

[The Combat Reborn Team 原版](https://github.com/FFXIV-CombatReborn/ZodiacBuddyReborn)的国服适配分支，由 [pearleye](https://github.com/pearl-eye) 维护，沿用 [AGPL-3.0](LICENSE)。本次修复基于上游 `7.5.6.1`，适用于国服卫月 API 15，界面仍以英文为主。

## 安装与使用

1. 在卫月设置的自定义插件仓库中添加下面的地址并保存。
2. 在插件安装器中搜索 **ZodiacBuddy Reborn CN**，安装后输入 `/pzodiac` 打开设置。

```text
https://raw.githubusercontent.com/pearl-eye/Dalamud-Plugins-CN/main/repo.json
```

国服版与原版共用内部名称 `ZodiacBuddyReborn`。如已安装原版，请先备份配置并卸载原版，再从国服仓库安装。

**联网说明**　插件登录后会定期向上游服务 `zodiac-buddy-db.fly.dev` 查询光加成。报告加成时，请求中包含角色 ContentID、数据中心、服务器、副本区域编号和检测时间。详见 [BonusLightManager.cs](ZodiacBuddy/BonusLight/BonusLightManager.cs)。

## 国服修复

- 理符任务使用国服游戏数据识别发放人、军队与佣兵任务菜单、领取报酬选项和护送动作。
- 理符任务和危命任务通过对象编号与本地名称识别交互物、触发 NPC、护送对象和战斗目标。

## 黄道文书操作

点击理符任务可传送至附近的以太之光。

![image](https://github.com/user-attachments/assets/c74a3b33-fa73-41a1-a379-31e6105c8879)

点击副本可打开任务搜索器并定位到对应副本。

![image](https://github.com/user-attachments/assets/04bfd279-b8c1-461e-8a6f-778364fc4382)

## 本地构建

在 Windows 上安装 .NET 10 SDK 和 PowerShell 7，准备好国服卫月 API 15 程序集后，在仓库根目录运行以下命令。

```powershell
./scripts/Build.ps1 -Version 7.5.6.1 -Revision 1
```

脚本优先使用 `DALAMUD_HOME`，默认查找 `%APPDATA%\XIVLauncherCN\addon\Hooks\dev`，也可用 `-DalamudPath` 指定目录。将 `artifacts/latest.zip` 和 `artifacts/repo.json` 一起上传至对应的 GitHub Release。上例的标签为 `cn-v7.5.6.1-r1`，程序集版本保持为 `7.5.6.1`。
