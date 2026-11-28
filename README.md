# 更多的功能和物品

《更多的功能和物品》是 A、B 两方为《未知伤亡》（Casualties Unknown）共同制作的生存内容模组。当前模组菜单显示版本 **0.62**。

## 功能

- **生存与料理**　用不同液体洗澡，制作面团糊糊、烙饼和三种烤肉，用保鲜袋或腰包减缓食物腐坏。
- **战斗与探索**　使用四种回旋镖、驱虫喷雾和可投掷的下坠物。迷你战争机器人会巡逻，开火前会拉出红色瞄准线并发出警报。
- **随身装备**　工具系绳能系住脱手物品，转存夹能在电池间转移电量，定位器能寻找还未遇见的商人。还有哑铃、心形吊坠、手套和不死图腾。
- **维生舱与设置**　商人会发布物资收购。主菜单左上角轮盘可查看版本，也可选择是否在新开局生成 EXP 测试箱。

## 安装

游戏版本为 1.0.2，前置为 BepInEx 5.4.23.5 和 CUCoreLib 1.1。将发布包中的 `BepInEx` 解压到游戏根目录。曾装过开发版时，先移出旧的 `BepInEx/plugins/UCContentPack` 文件夹。

联机使用 Together 5.5.5-cu-port。房主和客机需安装同一构建的 Together 与同一内容包。敌人、伤害与掉落由房主确认，客机在两次更新之间平滑绘制绳索和部分投掷轨迹。

## 从源码构建

源码项目位于 `src/UCContentPack`。安装 .NET SDK，并在游戏目录配置好 BepInEx 和 CUCoreLib 后，从仓库根目录运行下列命令。用实际游戏路径替换示例路径。

```powershell
dotnet build src/UCContentPack/UCContentPack.csproj -c Release -p:GameDir="D:\Games\Casualties Unknown"
```

将生成的 `src/UCContentPack/bin/Release/UCContentPack.dll` 与 `BepInEx/plugins/More features and items/content` 一起放入游戏的 `BepInEx/plugins/More features and items`。
