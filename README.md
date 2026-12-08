# ReportStudio 报表工坊

给医院信息科/实施用的报表工具：**点一张模板，出统计表，一键在浏览器打开**。

不接大模型。所有 SQL 都由模板 + 字段映射 + 方言规则生成，同一份配置永远出同一句 SQL。
哪一步错了，日志里能指到那一行，不会出现"模型今天心情不好"。

![主界面](docs/images/desktop.png)

---

## 为什么不做成"说话出报表"

这条路试过。本地 7B 模型不懂医院库：表名认错、字段认错、把 Oracle 函数写成 SQLite 的
`julianday`，拿来就得改。更致命的是——**实施无法判断它改没改对**。报表数字错了，医生
不会来问"你的 SQL 哪一行错了"，只会问"为什么我这个月的量是 0"。

所以这个版本彻底换成确定性路径：

| | AI 版 | 本版 |
|---|---|---|
| SQL 来源 | 模型自由生成 | 模板 + 映射 + 方言规则拼出来 |
| 换个医院 | 重新祈祷模型认对表 | 重导字典、点几下映射就对 |
| 出错 | 看运气 | 报错原文 + 人话翻译 + 定位到字段 |
| 依赖 | 要跑 ollama、要显卡 | 一个 exe，离线可用 |

---

## 三步出报表

1. 左边点一张模板（「我的」在前，内置 12 张在后）
2. 选时间：开始/结束日期，或直接点「本月」「上月」「近 7 天」「近 30 天」
3. 「在浏览器打开」→ 打印、另存、发人

没有对话框。点完卡片结果直接就出来了，参数条也一起出现。

| 按钮 | 干什么 |
|---|---|
| 试运行 | 按当前参数重跑 |
| 保存为我的报表 | 存进「我的」，下次直接点 |
| 版式设计 | 改标题、列宽、合计行，出打印版式（HTML） |
| 复制可执行 SQL | 把 `@date_from` 换成真实日期，粘进 PL/SQL 就能跑 |
| 在浏览器打开 | 出表格页，可打印、可发人 |

---

## 更省事的两条路

不该每次都勾 33 行。两条路把"建一张报表"压到一两次点击：

**整表出明细** —— 「＋ 新建」→ 点面板上的「整表出明细」→ 全部字段一次勾成"明细"，
报告时间自动当范围，主键和内部 id 自动跳过，名字自动变成"XX明细"。确认一下、点保存，完成。
科主任说"把这个月的数据导我看看"，就是这条。

**复制这张改字段** —— 在左边「我的」卡片上**右键** →「复制这张，改几个字段」。
向导带着原来的 32 列勾选打开，只需要改动的那一两列，名字自动叫"XX 副本"。
改口径比从零建快得多，因为手上已经有现成结果能对照。

同一张卡片右键还有「复制成新的一张（原样）」；内置模板右键是「存成我的」，把当前库编译
出来的 SQL 冻结成一张固定报表。

做到这些的前提是"这张报表是用向导建的"——建的时候工具会把列配置存进
`%AppData%\ReportBox\specs\r{报表Id}.json`。老报表没有这个文件，会退化成从 SQL 里反推；
反推不出就提示重做一张。

---

## 自己建一张报表

「＋ 新建」进向导，三步，全程点选，不用打字写 SQL。

![新建报表](docs/images/wizard.png)

1. **选表** —— 默认落在字典里的「报告表」（如 `ICNRIS_UIS_EXAM_BG` 超声检查报告表），
   也能选任意一张。表不在当前账号下，在「表前缀」填 `RISF.`
2. **勾列 + 定用法** —— 每个字段右边一个下拉：

   | 用法 | 生成什么 |
   |---|---|
   | 不使用 | 不出现在 SQL 里 |
   | 明细 | `t.COL AS "中文名"` |
   | 分组 | 进 `GROUP BY`，同时出现在 SELECT |
   | 时间范围 | 进 `WHERE t.COL >= @date_from AND t.COL <= @date_to` |
   | 计数 | `COUNT(*)` 或 `COUNT(DISTINCT t.COL)` |
   | 求和 / 平均 / 最大 / 最小 | `SUM/AVG/MAX/MIN(t.COL)` |

3. **看 SQL + 起名** —— 右边实时出 SQL，存下来就是一张报表，出现在左侧「我的」

时间列会自动勾成"时间范围"，**只勾一个**（优先"报告时间"）。勾多了明细里会多出几列没用
的时间，反而糊涂。

---

## 连院内库

顶栏「＋」加数据源，选类型、填连接串：

- **Oracle**：`User Id=读账号;Password=***;Data Source=172.16.x.x:1521/orcl`
- **SQL Server**：`Server=...;Database=...;User Id=...;Password=...`

加完点「识别库结构」，工具去库里读表和字段，之后的 SQL 就按**这个库的方言**写：

| 算法 | Oracle | SQL Server | SQLite（演示库） |
|---|---|---|---|
| 分钟差 | `(a-b)*24*60` | `DATEDIFF(MINUTE,b,a)` | `(julianday(a)-julianday(b))*1440` |
| 转日期 | `TO_DATE('...','YYYY-MM-DD')` | `CONVERT(date,'...')` | `date('...')` |

演示库（SQLite，内置 RIS 结构）只是用来把界面跑通的，**出真数必须换成院内库**。数据源停
在演示库、报表却按 Oracle 表名建的时候，界面会直接告诉你「当前数据源里没有这张表」。

命令行也能加、能测，适合远程给人装：

```
ReportStudio.exe --testconn="Oracle|User Id=..;Password=..;Data Source=host:1521/svc"
ReportStudio.exe --addsource="Oracle|User Id=..;Password=..;Data Source=host:1521/svc"
```

结果写到 `%AppData%\ReportBox\testconn.log`、`addsource.log`。

---

## 换一家医院怎么办

这是整套东西的重点。**表名字段每家都不一样，但"要统计什么"是一样的。**

1. 导入该院的数据库字典（`.doc / .docx / .xlsx / .rtf / .html` 都能读）
2. 工具按字典里的逻辑名+物理名，把 34 个逻辑槽位（报告医生、审核时间、检查部位、阴阳性…）
   和物理字段对上
3. 对不上的那 5–6 个，界面上点一下选出来，存进映射，以后复用

不用维护 129 张表 3210 个字段，只维护**没认出来的那几个**。
导入过的字典存在 `%AppData%\ReportBox\`，下次打开直接用，不用重导。

---

## 参数名为什么是 @date_from / @date_to

`from` 在 Oracle 里是保留字，`:from` 报 `ORA-01745 无效的主机/绑定变量名`。
所以参数一律 `@date_from` / `@date_to`；复制可执行 SQL 时替换成 `TO_DATE('2026-11-01','YYYY-MM-DD')`。

---

## 报错对照

界面会把常见报错翻成人话，原码也留着：

| 报错 | 意思 | 怎么办 |
|---|---|---|
| ORA-00942 | 表或视图不存在 | 表前缀没填（`RISF.`），或账号没这张表的权限 |
| ORA-00904 | 字段名无效 | 字典和库里版本不一致，重新识别库结构 |
| ORA-01745 | 绑定变量名不合法 | 参数撞保留字，把 `@from` 改成 `@date_from` |
| ORA-00936 | 缺表达式 | SQL 里混进了别家数据库的函数，查方言 |
| no such table | 数据源还在演示库 | 右上换库，或按这个库重建报表 |

---

## 打包

```
dotnet publish -c Release -r win-x64 --self-contained true ^
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true ^
  -p:EnableCompressionInSingleFile=true
```

产物在 `desktop\bin\Release\net10.0-windows\win-x64\publish\ReportStudio.exe`，单文件约 80MB，
免装 .NET，院里任何一台 Windows 双击就能跑。

---

## 结构

```
desktop/      WPF 界面
  MainWindow.xaml(.cs)          三栏：模板库 / 结果 / SQL
  TemplateEditorWindow.xaml(.cs) 建模板向导
  DictWindow.xaml(.cs)          字典导入 + 目标库类型
  SqlPortable.cs                方言转换、参数名归一、中文别名加引号
  CliTools.cs                    --testconn / --addsource
Services/     模板库、SQL 编译、执行、版式渲染、报表存取、字典解析、库结构识别
Models/       报表、映射、版式、字典的数据结构
docs/         说明图
```

`Views/`、`Controllers/`、`wwwroot/` 是早期 web 版残留，不参与桌面编译。

---

## 和 ReportBox 的关系

ReportBox 是同一套底座上的 AI 版（说话出 SQL），本项目是从它分出来的**确定性版本**。
两者共用 `%AppData%\ReportBox` 数据目录——字典、数据源、映射、模板可以直接互相用。
