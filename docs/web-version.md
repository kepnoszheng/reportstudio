# ReportBox · 医院报表工具（独立版）

一个能带到医院现场部署的报表工具：实施连上医院库，写 SQL 或用可视化拖字段，保存成报表，之后网页打开就是表格，能导 Excel。

不依赖 RIS/HIS 主程序，单独一个 exe，自带元数据库。

核心设计只有一条：**适配成本要靠配置解决，不能靠改代码。** 所以工具里有一层「映射配置」，把模板和厂商表结构彻底解耦。

## 它解决什么问题

医院里「临时统计个数据」的需求永远有：科主任想看本月各医生工作量、院长想看设备利用率、质控科想看急诊超时。这类需求走研发排期要几周，写死在产品里又不灵活。

而适配所有厂商 RIS 是不现实的——卫宁、东软、创业、蓝网、英飞达每家表结构都不一样，同一家不同医院版本都能不一样。如果每换一家医院就改一遍 SQL，实施就成了代码搬运工。

所以 ReportBox 拆成两层：

- **模板层**：只写标准字段，比如「报告医生」「阳性标记」「出报告时长」，不出现任何物理表名；
- **映射层**：每家医院配一份，说明「你们库里的哪些列对应这些标准字段」。

模板写一遍，永久通用。新医院来了，配映射，不改 SQL。

## 快速开始

```bash
dotnet run --urls http://localhost:5020
```

打开 http://localhost:5020 ，账号 `admin` / `admin123`（在 `appsettings.json` 里改）。

首次启动会做三件事：

1. 建立自带元数据库 `reportbox.db`（存数据源、映射配置、报表定义）；
2. 生成演示库 `demo.db`（6 科室、8 医生、320 条检查、约 300 份报告）；
3. **自动识别演示库并生成一份映射配置**，再导入 4 张示例报表。

所以第一次打开就能跑通全流程，没有医院库也能演示。

## 三层结构与三个入口

物理层：任意厂商任意库，表名是天书，这一层永远不该去统一。

映射层（Mapping Profile）：一套标准字段接到真实表上。**这是整个工具的核心。**

模板层：12 张内置模板 + 你新建的报表，只引用标准字段。

在这之上，实施有三种方式建报表：

### 1. 模板（最省力，覆盖约七成需求）

模板库里 12 张，覆盖工作量、运营、趋势、质控、分析、明细六类：

| 模板 | 说明 |
|---|---|
| 报告医生工作量 | 报告数、阳性率、平均出报告分钟、退改次数 |
| 审核医生工作量 | 审核例数、退改次数（不与书写量相加） |
| 科室报告量与阳性率 | 按报告科室看负荷 |
| 申请科室开单量 | 开单量、急诊数、急诊占比 |
| 设备检查量与阳性率 | 设备负荷与实际阳性产出 |
| 月度检查量趋势 | 按月看业务量 |
| 每日检查量 | 排班与调度参考 |
| 急诊报告时效 | 急诊量、平均分钟、超 60 分钟数 |
| 超时报告明细 | 超时逐条清单，可直接给科主任 |
| 退改次数排行 | 报告质量考核 |
| 患者年龄段分布 | 客群结构 |
| 报告明细清单 | 抽查、核对、导出 |

导入时选一份映射，**SQL 一行都不用改**。

### 2. 写 SQL

左侧编辑器写语句，参数用 `@from`、`@to`，右侧立刻出现参数输入框（默认值支持 `today`、`-30`、`2026-01-01`）。

也可以直接用标准字段写，让映射帮你翻译：

```sql
SELECT {report.author_name}          AS 报告医生,
       COUNT(*)                      AS 报告数,
       SUM({report.positive_flag})   AS 阳性数
FROM {report}
WHERE {report.report_time} >= @from AND {report.report_time} <= @to
GROUP BY {report.author_name}
ORDER BY 报告数 DESC
```

设计器里能看到编译后的真实 SQL，也能继续手改。

### 3. 可视化拖字段

选表 → 勾字段 → 填别名 → 选聚合 → 加条件 → 生成 SQL 写回编辑器。适合「就是想筛一下明细」这类简单需求。

## 映射配置怎么工作

标准模型有两张主表（一张报表只 FROM 一张，永不跨表 join）：

- **检查记录**：检查号、患者、性别、年龄、设备、部位、申请科室、检查时间、急诊标记、月份、年龄段、阳性标记
- **报告记录**：检查号、报告医生、审核医生、报告时间、审核时间、设备、报告科室、退改次数、阳性标记、急诊标记、出报告时长、月份、年龄段

每个标准字段对应一条 **SQL 表达式**，表达式里 `{{t}}` 代表本表。这一条设计吸收了所有厂商差异：

```sql
-- 字段换了个名
{{t}}.PAT_NAME

-- 存的是编码，要判断
CASE WHEN {{t}}.POS_FLAG IN ('1','Y') THEN 1 ELSE 0 END

-- 名字在别的表，用子查询
(SELECT d.DEPT_NAME FROM DEPT d WHERE d.ID = {{t}}.DEPT_ID)

-- 时长口径各家算法不同，表达式里带方言
ROUND(({{t}}.REPORT_TIME - {{t}}.EXAM_TIME) * 24 * 60, 1)          -- Oracle
DATEDIFF(minute, {{t}}.EXAM_TIME, {{t}}.REPORT_TIME)               -- SQL Server
TIMESTAMPDIFF(MINUTE, {{t}}.EXAM_TIME, {{t}}.REPORT_TIME)          -- MySQL
```

### 自动识别

新建映射时，工具会：

1. 按表名猜主表（`EXAM_INFO` / `STUDY` / `RIS_REPORT` 这类）；
2. 按列名把 20 个标准字段对上，列名归一化处理（`PATIENT_NAME`、`PatientName`、`PATIENTNAME` 都认）；
3. 申请科室、报告医生这类要关联别表取名字的，自动生成子查询；
4. 派生字段自动生成——阳性/急诊的 `CASE` 抹平、时长按当前库方言算、月份按方言截；
5. 检查表和报告表分两张的，缺的那边自动用子查询补齐（阳性在报告表、设备在检查表，这种最常见）。

**猜出来的只是草稿，猜错的在界面上改一下。** 实测在内置演示库上，自动识别能让 12 张模板全部跑通，不改一个字。

### 复用

- **导出 JSON** → 同厂商下一家医院 **导入** → 换个数据源 → 模板自检 → 完事。10 分钟。
- 一家新厂商从零配一次，熟练后 1–2 天。

### 模板自检

映射配完点「模板自检」，拿 12 张模板逐个编译并试跑，直接告诉你：

- 可运行：字段齐、SQL 在目标库跑通；
- 无数据：跑通了但这段日期没数据；
- 缺字段：模板需要的标准字段还没映射，回上一页补；
- 报错：映射了但表达式写错，按提示改。

这份清单就是给实施的自检单，也是给客户看「这个库能做什么」的证明。

## 支持的数据库

| 类型 | 驱动 | 连接串示例 |
|---|---|---|
| SQL Server | Microsoft.Data.SqlClient | `Server=10.0.0.10;Database=RIS;User Id=ris_reader;Password=***;TrustServerCertificate=True` |
| Oracle | Oracle.ManagedDataAccess.Core | `User Id=ris_reader;Password=***;Data Source=10.0.0.10:1521/ORCL` |
| MySQL | MySqlConnector | `Server=10.0.0.10;Port=3306;Database=ris;User ID=ris_reader;Password=***` |
| PostgreSQL | Npgsql | `Host=10.0.0.10;Port=5432;Database=ris;Username=ris_reader;Password=***` |
| SQLite | Microsoft.Data.Sqlite | `Data Source=demo.db` |

驱动分开引用，缺哪个库不影响其他库。加新库只需在 `Services/DbFactory.cs` 加一个分支、在 `Services/Dialects.cs` 补几段方言。

## 安全设计

报表工具必然要放开 SQL，所以护栏要清楚：

| 风险 | 处理 |
|---|---|
| 非查询语句 | 剥注释和字符串字面量后，只允许 `SELECT`/`WITH` 开头、禁止分号串联，拦 `insert/update/delete/drop/alter/create/truncate/exec/merge/call/backup/shutdown` 等 |
| 慢查询拖垮生产库 | 20 秒超时；读满 5000 行即停 |
| 注入 | 参数全部走驱动参数绑定，不拼字符串 |
| 权限过大 | **建议给报表单独开只读账号（只有 SELECT）** |

最后一条最重要。程序里的校验是防手滑，不是防恶意；真正的边界应该是数据库账号权限。

日期参数还有一处细节：结束日期统一补成当天 23:59:59（Oracle 等库直接绑 `DateTime`，避免 `NLS_DATE_FORMAT` 隐式转换导致「少一天」）。

## 部署到现场

```bash
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true
```

产出单个 exe（约 80–100 MB，自带运行时），拷到现场机器双击即可，目标机器不需要装 .NET。

需要带走的只有：`appsettings.json`（改账号密码）和 `reportbox.db`（已有映射与报表时）。

## 目录结构

```
reportbox/
├── Program.cs                 DI、认证、启动初始化
├── Models/
│   ├── ReportDef.cs           数据源、报表、参数
│   └── Semantic.cs            标准模型（逻辑字段）+ 映射配置
├── Services/
│   ├── MappingStore.cs        映射存取 + 自动识别 + 跨表补全
│   ├── SemanticCompiler.cs    {report.xxx} → 真实 SQL
│   ├── Dialects.cs            方言：时长、月份、日期、布尔抹平
│   ├── TemplateLibrary.cs     12 张标准模板（只用标准字段）
│   ├── DbFactory.cs           按类型建连接、Oracle 参数改写
│   ├── ReportStore.cs         元数据库 CRUD（SQLite）
│   ├── ReportExecutor.cs      执行、超时、行数上限、导出
│   ├── SqlSafety.cs           语句白名单、参数提取
│   ├── SchemaReader.cs        读目标库表/字段
│   └── DemoDb.cs              内置演示库
├── Controllers/               Account / Home / Report / Design / Mapping / Source / Template
├── Views/                     7 个页面
└── wwwroot/css/site.css
```

## 已知局限

- 登录是单账号，没有多用户与角色（现场给实施用，够用）；
- 数据源连接串明文存在 `reportbox.db`，生产建议配合 Windows 凭据或只读账号；
- 不支持图表，只出表格（导到 Excel 再画图更快）；
- 不支持定时执行、邮件推送、需求工单（规划中）；
- MySQL 驱动当前为 2.3.7，有已知中危通告，上线前升级到 2.4+ 并回归测试；
- **国产库（达梦、人大金仓）尚未接入**，信创项目要补；
- Oracle / SQL Server / PG 的方言表达式只做了编译期验证，**没在真实医院库上跑过**，第一次上现场需要联调。

## 和商业报表工具比

润乾、帆软那类是完整产品：图表、填报、大屏、调度、权限体系。ReportBox 只做一件事——**让实施用最低成本把一句「帮我统计下 X」变成一张能点开的网页报表**。

代价是功能少。好处是：单文件部署、无授权费用、源码可改、跟现有系统零耦合，而且模板与厂商表结构真正解耦——这是商业工具卖实施服务时最贵的那部分工作。
