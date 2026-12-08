// 共享的 Services 文件原本跑在 Web SDK 下，靠隐式 using 拿到这些命名空间；
// 桌面项目（WindowsDesktop SDK）的隐式 using 集合不同，这里补齐，避免去改已经验证过的共享代码。
global using System.IO;
global using System.Linq;
global using System.Net.Http;
global using Microsoft.Extensions.Configuration;
