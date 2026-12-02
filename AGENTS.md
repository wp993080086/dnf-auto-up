# Agent 说明

本仓库是 Windows 桌面程序 **DNF 自动增幅**（C# / .NET 8 / WinForms）。它按采集的小图在游戏里点击，并用系统 OCR 读增幅等级。

## 先看哪里

- 使用者说明：`README.md`
- 游戏里的实际操作顺序：`docs/flow.md`。改自动化行为时以这份为准。
- 程序现在怎么实现：`docs/implementation.md`

## 改代码时

- 和使用者用中文。代码注释用中文，已有的类型名、热键名、配置字段保持原样。
- 先看 `docs/flow.md` 里对应的一步，再改 `AutomationEngine`。不确定游戏里会弹出什么时，先问，不要自己加点击。
- 空界面不能按 ESC，连按会打开系统菜单。增幅确定只点一次。券的第二个确定叠在第一个上面，点新出现的那颗，不重复点原来那颗。
- 只改任务需要的代码，沿用现在的写法和命名。
- 不主动提交或推送。不引入用不到的库，不把密钥写进仓库。
- 行为改动用 `dotnet test tests/DnfAutoUp.Tests.csproj -c Release` 看模拟边界。游戏本身通常不在这台机器上。

## 构建

```bash
dotnet build -c Release
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

需要 .NET 8 SDK，系统为 Windows 10 19041 或更高。
