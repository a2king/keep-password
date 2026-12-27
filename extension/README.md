# 连接 Chrome / Edge

浏览器扩展通过 Native Messaging 宿主连接正在运行的 Keep Password 桌面端。当前支持 Chrome / Edge 等 Chromium 浏览器，不支持 Firefox。

## 从浏览器商店安装（推荐）

Chrome 扩展：[Chrome 应用商店](https://chromewebstore.google.com/detail/keep-password/ecbikdbafaiflkgkniadmgeoklaaadfd?hl=zh-CN)

Edge 扩展已上架（私有）：[Microsoft Edge 加载项](https://microsoftedge.microsoft.com/addons/detail/lbkhkkkmnbhnnmimhadmjappokdfkpgd)

- 商店标识：`0RDCKGQT5LVS`
- CRX ID：`lbkhkkkmnbhnnmimhadmjappokdfkpgd`

商店版的扩展 ID 是固定的。安装包里的扩展也带固定 ID。安装或启动桌面端时，会把这些 ID 写进当前 Windows 用户的 Native Messaging 注册表，并认领本机 Edge、Chrome 里已经装好的 Keep Password 扩展。不必再运行注册脚本。私有扩展仍需先通过商店页连接后才能安装。也可在客户端「设置 → 浏览器扩展」打开商店页。

桌面端和扩展可以不分先后安装。如果扩展是后装的，重新打开一次桌面端，再完全退出并重新打开浏览器。换电脑、重装系统，或桌面端换了安装目录之后，同样再启动一次桌面端即可。

## 从本地文件夹加载（开发调试）

## Windows 首次连接

1. 启动并解锁 Keep Password。
2. 在 Chrome 打开 `chrome://extensions`，或在 Edge 打开 `edge://extensions`。打开「开发者模式」，点击「加载已解压的扩展」，选择安装目录里的 **extension 文件夹**（其中应包含 `manifest.json`）。
3. 复制扩展卡片中的 **ID**，它是 32 位小写字母，例如 `abcdefghijklmnopabcdefghijklmnop`。此处示例不是你实际的 ID。
4. 在 **Keep Password 安装目录** 打开 PowerShell，运行下面的命令，把示例 ID 替换为刚复制的 ID：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\extension\register-windows.ps1 -ExtensionId "abcdefghijklmnopabcdefghijklmnop"
   ```

   脚本只注册当前 Windows 用户，不需要管理员权限。默认查找安装目录根部的 `KeepPassword.NativeHost.exe`，也兼容旧的 `native-host` 子目录；都找不到时再找默认安装位置 `%LOCALAPPDATA%\Programs\KeepPassword`。可显式指定其他发布目录的宿主：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\extension\register-windows.ps1 -HostExe "D:\Apps\KeepPassword\KeepPassword.NativeHost.exe" -ExtensionId "abcdefghijklmnopabcdefghijklmnop"
   ```

   追加 `-WhatIf` 可以检查参数和宿主路径，不写入配置或注册表。不要只复制单独一个宿主 EXE；它需要同目录中的配套发布文件和运行时。
5. 刷新登录网页。扩展刚安装或更新时，已经打开的网页需要重新加载。
6. 在保险库里保存该网站的登录条目，填写实际的网站地址。点击网页里的**密码框**，扩展会自动在输入框附近显示匹配账号。选择账号后直接填入账号和密码。仅当保险库锁定时需要输入短密钥。扩展按钮和 `Ctrl+Shift+L` 仍可用于手动重新打开候选框。

聚焦网页密码框会主动显示候选框，但不会自动填入密码，也不会自动提交表单；需要你主动选择账号。首次使用新保险库需要先在 Keep Password 中解锁一次，以生成当前 Windows 用户保护的候选索引；以后程序锁定时仍可显示候选，首次填充时用短密钥解锁客户端。若快捷键被其他扩展占用，可在 `chrome://extensions/shortcuts` 或 `edge://extensions/shortcuts` 调整。

Chrome 和 Edge 加载同一扩展时，ID 可能不同。分别取得两个浏览器的 ID，各运行一次注册命令；脚本会保留已经注册的 ID。移动扩展目录后 ID 可能改变，需要重新注册；移动安装目录后宿主路径也需要重新注册。

## 使用单独下载的扩展包

Release 中的 `KeepPassword-Chrome-Extension-<版本>.zip` 与安装目录里的 `extension` 文件夹内容相同，适合单独更新扩展：

1. 先安装同版本的 Keep Password 桌面端（扩展必须配合桌面端和 Native Host 使用）。
2. 把压缩包解压到一个**固定位置**，例如 `D:\Apps\KeepPassword-Extension`。之后不要移动或删除这个文件夹，否则扩展 ID 可能改变。
3. 在扩展管理页「加载已解压的扩展」，选择解压后的文件夹（其中直接包含 `manifest.json`），复制扩展 ID。
4. 在解压后的文件夹里运行注册脚本。桌面端装在默认位置时不需要 `-HostExe`，否则用 `-HostExe` 指向安装目录里的 `KeepPassword.NativeHost.exe`：

   ```powershell
   powershell -NoProfile -ExecutionPolicy Bypass -File .\register-windows.ps1 -ExtensionId "实际扩展ID"
   ```

以后更新扩展时，把新版本解压覆盖到同一个文件夹，在扩展管理页点击「重新加载」即可，ID 不变，不需要重新注册。

## 如何判断连接问题

### v1.3.0 工具栏弹窗

- 点击「复制账号」「复制密码」「复制验证码」可直接复制当前网站匹配账号的对应字段。需搭配 v1.3.0 桌面端，客户端校验网站后写入系统剪贴板，插件只接收操作结果。敏感内容按桌面端的剪贴板期限自动清除。
- 导入网站图标时，在已解锁的桌面端保持条目无未保存修改，打开对应网页并展开扩展中的匹配账号，点击「导入图标」并确认替换。扩展读取浏览器提供的站点图标，只更新选中的条目，桌面端可恢复自动匹配。
- 账号按最近使用优先展示，三个及以上账号时可在当前网站内筛选。点击账号行可展开更新密码和填入验证码操作。
- 扩展通过浏览器的 `favicon` 权限显示当前网站图标，无法加载时回退为域名缩写。

- 注册和改密时，点扩展图标可以生成密码，或主动读取页面上标记为新密码的字段。请在提交网页前核对用户名或选中已有账号，再确认保存。写入需要桌面端已解锁。更新会保留最近十次被替换的密码，可在桌面的快捷搜索面板里授权复制。
- 登录时仍可点网页密码框，也可从弹窗打开登录填充。进入二次验证后，插件在顶层页面识别动态验证码输入框（包括标准 `one-time-code`、阿里云 RAM 虚拟 MFA 安全码及部分六格输入框），只提示匹配且配置了 TOTP 的账号。未出现提示时可点击输入框或通过扩展弹窗手动填入。生成密码仍识别 `new-password`。
- 桌面端、快捷搜索和扩展共享保险库的解锁状态，锁定后再次操作需解锁。登录后 3 分钟内，同一标签页、同源的验证码提示会优先展示刚使用的账号。该记录仅用于排序，不保存短密钥或验证码。插件不会主动提交表单。
- 新建登录默认按来源匹配，即协议、主机和端口完全一致。已有条目可在桌面详情的「网址匹配」填写「主机」「来源」或「路径」，用来区分不同站点和同一 IP 上的服务。内网 HTTP 地址请明确填写 `http://`。

### 连接状态

新版扩展会在网页显示结果，扩展按钮也会显示 `OK` 或 `!`；将鼠标悬停在按钮上可查看具体原因。

| 提示 / 现象 | 处理方法 |
| --- | --- |
| 浏览器尚未连接 / Native messaging host not found | 重新注册宿主，核对当前浏览器显示的扩展 ID 和真实 EXE 路径 |
| Keep Password 客户端未运行 / 无法连接客户端 | 启动桌面程序，确保桌面程序和浏览器使用同一个 Windows 用户 |
| 请先解锁 Keep Password | 首次升级或候选索引不可用时，先在新版桌面程序解锁一次；此后可以保持锁定并使用浏览器填充 |
| 没有匹配的网站记录 | 检查保险库条目的网站地址是否匹配当前页面；内嵌登录页按密码框所在页面的域名匹配 |
| 无法访问当前密码框 | 刷新登录网页，重新点击密码框；浏览器设置页、扩展商店等受限页面不能注入扩展 |
| 密码框已变化 | 网站在确认过程中更新了表单，重新点击当前密码框再填充 |

扩展识别普通网页中的密码框。登录被拆成两步时，也会识别单独的用户名页，例如 Google 的 `/signin/identifier`：填入用户名后需要你自己点击下一步，进入密码页后再填充密码。同一页里已经有密码框时，仍等你点到密码框再出现候选。关闭的 Shadow DOM、自绘输入框或把密码框伪装成其他控件的网站仍可能无法识别。

## 开发目录使用

源码中的 `extension` 可直接加载，但必须先发布 NativeHost，再把已发布的 EXE 路径传给注册脚本。现有 Windows 发布包将宿主放在安装根目录，**不是固定放在 `native-host` 子目录**。修改扩展后在扩展管理页点击「重新加载」，再刷新登录网页；修改桌面端 / NativeHost 后还需要重新构建并重启桌面程序。

扩展与宿主之间是一个常驻连接：浏览器第一次查询时启动 `KeepPassword.NativeHost`，之后的查询复用同一进程，空闲 5 分钟后自动断开退出。重新构建 NativeHost 前，先在扩展管理页「重新加载」扩展（或关闭浏览器），否则 EXE 仍被占用。登录页加载时扩展会预取当前站点的候选（只含名称、用户名和域名），聚焦密码框时直接显示，再在后台刷新一次。

候选框是扩展自己的页面（`chooser.html`），总是挂在标签页的顶层页面上。登录框在 iframe 里时（例如 163 邮箱的 `dl.reg.163.com`），候选框也不会被 iframe 边界裁掉，网页脚本也读不到候选名单和短密钥。授权后的账号密码由后台直接送回密码框所在的 frame 填入。

扩展回归检查（需要 Node.js）：

```powershell
node --test extension/tests/*.test.cjs
```

## macOS / Linux

同样先加载扩展并复制实际 ID，然后运行：

```bash
bash extension/register-unix.sh /absolute/path/to/KeepPassword.NativeHost 实际扩展ID
```

桌面端需要保持运行并解锁。这套浏览器连接独立于普通桌面程序的自动填充能力。
