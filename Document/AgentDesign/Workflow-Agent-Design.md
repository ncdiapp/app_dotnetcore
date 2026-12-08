# App Workflow Agent — Design / 开发计划

**状态：** Draft v0.26，供产品讨论和其它 AI 编程工具实施；**部分实现（Phase 1 基础切片 + Phase 2 整包计划与首批写工具 + API 双路径 Path A/B，见下方“实施进度”）**，整体远未完成，不能按正式首版交付对待。

**实施进度（2026-12-03，API 双路径 Path A / Path B）：**

| 项 | 状态 | 实现位置 |
|---|---|---|
| 契约 `section=importPaths` + 修正 Type 71 为 live API；推荐标准：Path A=任意 Form 上 Call API（含汇率/计税 enrichment），Path B=纯 ApiTableImport | 已实现 | `WorkflowContractCatalog.cs` (wf-contract-4) |
| `add_task` / `BuildNewCommand` 支持 Type **71** + `restApiDbImportSettingId` + query/path mappings（`-1`=Iteration KEY） | 已实现 | `WorkflowChangeSet.cs`, `WorkflowConfigPlanPlugin.cs` |
| `workflow_config_one_task` / `ApplyCommandOptions` 接受 top-level `restApiDbImportSettingId` 与 param maps | 已实现 | `FormConfigCommandDataTransferService.cs` |
| Import Setting 工具 `import_cfg_list/get/create_from_api/ensure_tables/test_import` + 库 `platform-data-integration-config` | 已实现 | `ApiTableImportConfigPlugin.cs`, 迁移 **V100** |
| Agent 提示词决策门 + 种子 `api-import-paths.md` | 已实现（须跑 V109、重启、Reset Chat） | `V109__Workflow_ImportSetting_Consolidated_xhu.sql` (DualPath section), `AgentStarterSeeds/.../api-import-paths.md` |
| 单元测试 | 94 通过（`WorkflowConfig` filter） | `APP.BL.Tests/WorkflowConfig/*` |

**实施进度（2026-11-30，Phase 1 基础切片 + Phase 2 整包计划与首批写工具）：**

| 项 | 状态 | 实现位置 |
|---|---|---|
| Agent 常量（SkillKey / LibraryKey / HostSurface） | 已实现 | `APP.BL/AIAgent/GenericAgent/WorkflowConfigConstants.cs` |
| 版本化契约（27 个 workflowEmbedded Operation 类型、边 / 条件 / 标识语义、已知契约陷阱、诚实的工具清单） | 已实现，并用单元测试对照服务端枚举 | `.../WorkflowConfig/WorkflowContractCatalog.cs` |
| 纯函数结构校验器（根、悬空 / 循环 / 空显示边、重复 Sort、未支持类型、SQL 存错字段、Call API / Data Transfer 缺绑定、导入设置缺失、Batch 来源不全、外部 Transaction 引用） | 已实现 | `.../WorkflowConfig/WorkflowValidator.cs` |
| 只读工具 `workflow_get_module_and_task_config_guide` / `workflow_list_workflows` / `workflow_get_tasks_hierarchy` / `workflow_validate`（支持 HostContext 的 `workflowTransactionId`，冲突即拒绝） | 已实现 | `.../Plugins/WorkflowConfigPlugin.cs` |
| Agent Management 注册（计划表、库、9 个工具、Agent、订阅；重复部署不覆盖管理员修改；提示词只追加一次） | 已合并为单一迁移 `V095`（计划表 + 只读 / 计划 / 应用工具 + Agent 提示词；旧草稿创建的 Agent 通过带标记的追加补齐）；`V095` 旧版本已在开发租户 `TenantDB_PLMDOD` 生效，合并后的完整版本**尚未重跑** | `AppAI.Web/Migrations/V095__WorkflowConfiguratorAgent_xhu.sql` |
| 首轮真实聊天复盘修复：契约分节（每节 <6K 字符，测试强制）；`workflow_get_tasks_hierarchy` 返回服务端构建的可执行树 + `orphanCommandIds`；孤儿命令上的错误降级为警告。最新两轮真实对话已验证：模型按分节读取契约、孤儿命令 103 报告正确、调用 `workflow_validate` | 已实现并验证 | `.../WorkflowConfig/WorkflowTreeBuilder.cs` |
| **整包计划与应用（设计 §14.2）**：服务端不可变计划（`planRef` + `planHash`，绑定用户 / Agent / 对象 / 基准版本 / 操作内容）；`workflow_plan_configuration` 先在克隆上预演并重新校验，新增校验错误即拒绝；`workflow_apply_configuration_plan` 内部通过交互回调**由平台向用户确认一次**（模型无法传 `confirmed`），复核哈希 / 身份 / 版本（冲突即拒绝，写入前不改任何数据），先创建新命令并记录真实 ID，再用同一套代码在最新数据上应用并一次保存，回读校验；状态 planned / applying / applied / partial / failed / declined / superseded，原子状态切换防并发，partial 可幂等续作；`workflow_get_tasks_hierarchy` 返回 `revision`；首批操作：add_task（仅 Composition 200 / Execute SQL 42）、attach_task（可修复孤儿命令）、detach、remove_task、reorder、set_edge、set_sql、rename_task | 已实现；纯逻辑由单元测试覆盖，真实写入路径（CreateOneTransactionCommand / SaveOneWorkflowAutomation / 平台确认弹窗）已在开发租户 Workflow 2380 上经真实聊天端到端验证（把命令 103 挂到根并设置 SQL，数据库回读一致） | `.../WorkflowConfig/WorkflowChangeSet.cs`、`.../ConfigPlan/AgentConfigPlanStore.cs`、`.../Plugins/WorkflowConfigPlanPlugin.cs` |
| **新建 Workflow**：作为计划的**第一个操作** `create_workflow {name, applicationId?}`（不传 `workflowTransactionId`），同一个计划里后续操作（`add_task` 的 `parent` 省略即根命令等）直接配置新 Workflow，**仍然只有一次平台确认**。默认参数 Unit（`AppWorkflowAutomation`，18 个字段）和根 Composition 命令的构造已从 `AppTransactionController.PrepareNewWorkflowAutomation` 抽到 BL 的 `WorkflowDefinitionFactory`，控制器改为委托它（单一实现，不重复）；创建走和编辑器首次保存相同的 `SaveOneWorkflowAutomation`。计划阶段在合成根命令上预演；同名 Workflow 已存在、或聊天已绑定打开的 Workflow 时拒绝；创建后的 ID 记入 `CreatedIdsJson`（键 `__workflow`），中断后可幂等续作。 | 已实现并在开发租户经真实聊天验证（创建 Workflow 2381：1 个参数 Unit / 18 个字段 / 表单 / 根命令 + 子命令，结构与编辑器创建的 2380 一致）；`applicationId` 必须在当前用户的 Application 列表（与聊天里的应用选择器同一来源）内，列表无法获取时拒绝创建（该校验为后加，尚未用真实聊天验证）；预览里的占位根命令显示为“the new Workflow's root command”，不再泄露内部占位 ID | `APP.BL/TenantBusiness/WorkflowDefinitionFactory.cs`、`.../Plugins/WorkflowConfigPlanPlugin.cs` |
| **`workflow_get_where_used_by_other_workflows` 与删除保护**：只读工具，列出**其它** Workflow 中通过外部 Transaction 边（`ChildActionList.ExternalTransactionId` = 本 Workflow）运行本 Workflow 命令的引用（可按 `commandId` 过滤）；`remove_task` 在计划阶段和应用前（写入前）都会自动检查，存在引用返回 `REMOVAL_REFERENCED`，检查本身无法执行返回 `REMOVAL_UNCHECKED`（失败即关闭，建议改用 detach）。实现为对 `AppProjectWorkFlowAction.FormulaExpression` 的 `LIKE` 粗筛 + JSON 精确匹配（避免 12 命中 123）。**范围限制**：不检查 Windows Scheduler 任务、菜单、Batch 来源等其它引用。 | 已实现；JSON 解析 / 过滤有单元测试；已在开发租户只读核对存储格式（`"ExternalTransactionId":N` 紧凑 JSON，开发库当前无外部边数据，所以真实命中路径未用实际数据验证） | `.../WorkflowConfig/WorkflowUsageFinder.cs`、`.../Plugins/WorkflowConfigPlugin.cs`（`workflow_get_where_used_by_other_workflows`）、`.../Plugins/WorkflowConfigPlanPlugin.cs`（`CheckRemovalReferences`） |
| **外部 Transaction 任务边**：计划新增操作 `attach_external {transaction, task, parent?, position?, skip?, continueOnError?, predictValue?}`（运行**另一个** Transaction 里的命令，`task` 为该命令在对方 Transaction 内的 ID）和 `detach_external {transaction, task, parent?}`。边的形状与编辑器 `applyExternalCommand` 一致（`ExternalTransactionId` + `CommandId` + 显示名 `External: <名称>`）；对方命令通过与校验器相同的解析器读取，不存在 / 无法访问 / 指向本 Workflow 自身 / 重复挂载均拒绝；预演与应用使用同一解析器；预览提示“外部任务在新记录上下文运行，记录键为空”；对方 Transaction 从不被修改，新增边引入的循环 / 缺失仍由“新增校验错误即拒绝”拦住；保存时 `SaveOneTransactionCommandActionList` 会再验证外部命令存在。`reorder` 仍不支持含外部边的父命令。 | 已实现并在开发租户经真实聊天验证（2380 的根命令下挂上 2381 的命令 106，`workflow_validate` 0 错误 / 0 警告 / 1 条 `EXTERNAL_TASK_CONTEXT` 提示，数据库中边为 `ExternalTransactionId=2381, CommandId=106`）；纯逻辑另有单元测试。**尚未校验用户对“对方 Transaction”的访问权限**（属“写入权限细化”）；边的显示文本以后会被平台在读取时按自己的规则（`User Defined: ` / `Extrenal: ` 前缀）重新生成，无功能影响 | `.../WorkflowConfig/WorkflowChangeSet.cs`（`AttachExternal` / `DetachExternal` / `WorkflowChangeOptions.ExternalCommands`）、`.../Plugins/WorkflowConfigPlanPlugin.cs` |
| **Workflow 编辑器右侧 Configurator 区域（§6.3 第 1–4 点）**：编辑器的 AI 按钮不再打开旧的悬浮硬编码 Agent，而是在右侧打开可拖拽调宽的 `ConfiguratorAgentDock`（`kind="workflow"`），使用 Agent Management 里的同一个受管 Agent `app-workflow-configurator`。后端新增会话键 `workflow-config:{userId}:{workflowId}:{scope}`（含“键必须属于当前用户”校验）、`EnsureWorkflowConfigSession`、`SharedAgentController.EnsureWorkflowConfigChat`；前端新增 `genericAgentSvc.EnsureWorkflowConfigChat`；HostContext 传 `surface=workflow-automation` 与 `workflowTransactionId`（工具读取它作为默认 Workflow）。新增宿主工具 `request_workflow_reload`（应用计划成功后调用）→ 编辑器弹“重新加载”确认；编辑器有未保存修改时，聊天被锁定并要求先“保存”或“丢弃并重新加载”，Agent 写库后若仍有本地修改，只提供“丢弃并重新加载”，不会先保存覆盖。未保存的新 Workflow 只显示“请先保存”。V095 已追加 `request_workflow_reload` 工具行和“INSIDE THE WORKFLOW EDITOR”提示词段。 | 已实现：后端编译通过、前端 `tsc` 无错、工具清单反射测试通过；**尚未在运行中的应用里点开验证**（需重启应用并重跑合并后的 V095）。**未做**：`IsAiConfigured` / 管理员显示规则、独立 Agent 聊天里的“导航链接”。旧 `WorkflowAutomationAgentPanel.tsx` 与其后端 Controller 已不再被编辑器调用，但文件和 API 尚未删除（§6.3 第 6 点：待兼容审计后再决定） | `AppReact/src/components/workflow/WorkflowAutomationEditor.tsx`、`.../aiskill/ConfiguratorAgentDock.tsx`、`AppReact/src/webapi/genericAgentSvc.ts`、`AppAI.Web/Controllers/SharedAgentController.cs`、`.../GenericAgent/WorkflowConfigConstants.cs`、`.../AppGenericAgentSessionBL.cs`、`.../Plugins/WorkflowConfigPlanPlugin.cs` |
| **Form Config 复用（Data Transfer / 外枝 Transaction）**：HostContext 同时带 `transactionId`（= Workflow）、`workflowTransactionId`、`activeCommandOwnerTransactionId`（选中外枝时为 `ExternalTransactionId`）与 `forms[]`；`FormConfigPlugin.TryResolveHostTransactions` 识别 Workflow surface。V095 为 Workflow Agent 订阅 `platform-form-config`（保留 DT / find_fields / get_commands / get_command_detail / get_unit_fields / get_current_transaction_config；排除 `upsert_command` 等），并 Exclusion `insert_mockup_data`；提示词要求 API 导入走 upsert_data_transfer → plan add_task 59/43，禁止硬编码 VALUES SQL 冒充管道。 | 代码与 V095 已改；**须重跑 V095 并重启 AppAI.Web 后实测** | `FormConfigPlugin.cs`、`ConfiguratorAgentDock.tsx`、`WorkflowAutomationEditor.tsx`、`V095__WorkflowConfiguratorAgent_xhu.sql` |
| **API 导入本地仓 + 真 Iteration（聊天复盘）**：新一轮 2386 对话只 `attach_task` 了旧 Type 42 VALUES「Batch Import」，`IsBatchCommand=false`、无 Call API 59、无 DT；且把有数据的 `PLM_Product` 表当成已有 Data Model（`search_platform` 实际找不到 Transaction）。V095 追加订阅 `platform-transaction`（保留 propose_schema / execute_approved_schema / create_transaction_from_table / create_list_edit_form / get_*；排除 delete / create_application / matrix / layout / entity dropdowns），提示词强制：API response → 本地 Transaction/Form with tables **先于** Call API；Iteration 用 `workflow_config_one_task` 设 `IsBatchCommand`+真实 source，禁止 Type 42 VALUES 冒充。 | V095 已改；**须重跑 V095、重启、Reset Chat 后实测** | `V095__WorkflowConfiguratorAgent_xhu.sql` |
| **Iteration 双路径契约**：preferred = Workflow shell LOOP + KEY→External RID（`BatchCommandIterationRecordKey`）；legacy = peer-DM Iteration 按 KEY reload。契约 `section=iteration` / traps / 种子 `iteration-task-runtime.md` / 迁移 **V097**（含原 V098 壳路径提示，勿再跑 V098）。 | 代码+V097；**跑 V097、重启、Reset Chat** | `AppTransactionCommandBL.cs`、`AppMasterDetailDto.cs`、`WorkflowContractCatalog.cs`、`V097__WorkflowAgent_IterationRuntimeContract_xhu.sql` |
| **Call API 归属 + Iteration Composition + 子任务存不住**：Agent 在 Workflow 上 `add_task 59`（Tasks 的 Data Model=Workflow），因 `upsert_command` 被排除无法在 PLM 上建 59 再 `attach_external`；未配 Iteration Composition。手动 Composition 子任务存不住：`applyNewCommandToWorkflowTransaction` 把嵌套 Composition 误标 `IsWorkflowRootCommand=true`；客户端树跳过 `ExternalTransactionId` 子边。已修 React + V095 放开 `upsert_command` + 目标结构提示（Assign→Call API→Save under Iteration）。 | 代码已改；**重跑 V095、重启、硬刷前端、Reset Chat** | `WorkflowAutomationEditor.tsx`, `CompositionCommandSection.tsx`, `V095` |
| **决策门交互（Apply 不够用）**：用户反馈只有 Apply/Cancel，上游 API/Data Model 选错无法纠正。平台 plan/one-task 确认改为 Apply / **Revise（可写 note）** / Cancel；`reviseRequested`+`userFeedback` 回给模型。V095 追加 DECISION GATES：导入路径在写库前必须 `ask_user` 选 API（候选/新建/修错）与 Data Model（候选/新建），禁止直接跳到建 Task 的 Apply。 | 代码+V095 已改；**须重跑 V095、重启 AppAI.Web、Reset Chat** | `WorkflowConfigPlanPlugin.cs`、`V095__WorkflowConfiguratorAgent_xhu.sql` |
| **Data Model 默认全量 API Response**：用户纠正 `propose_schema` 只提少量字段；V095 追加 FULL API RESPONSE DATA MODEL：默认按 `api_cfg_get_api` 的完整 sample JSON（含嵌套/子集合）建表，禁止先提简化版，除非用户明确要求子集。 | V095 已改；重跑+Reset Chat | `V095__WorkflowConfiguratorAgent_xhu.sql` |
| **主动续配 + DT 失败根因**：聊天里用户需反复说 do next steps；Agent 在 API/DM 后改写「请到编辑器手工完成」。`upsert_data_transfer` 因未订阅 `agent-files` / 未 `file_read commands-knowledge.md` 报 `COMMANDS_KB_REQUIRED`，随后放弃。V095 订阅 `agent-files`（仅 file_read）+ COMMANDS KB / KEEP DRIVING 提示词；代码接受 `sourceFieldName` 别名、actionCode→settingParameterId 解析。 | 代码+V095；重跑+重启+Reset Chat | `FormConfigCommandDataTransferService.cs`、`V095__…` |
| **COMMANDS_KB 仍失败**：Workflow SkillKey 下无 `commands-knowledge.md`（仅 app-configurator 种子）；模型也常跳过 file_read。已种子 `AgentStarterSeeds/app-workflow-configurator/commands-knowledge.md`，且 `EnsureLoadedOrError` 在 upsert_* 时服务端自动加载（回退 app-configurator）。 | 需**重启 AppAI.Web**（新种子进输出目录） | `AgentCommandsKbSessionStore.cs`、`FormConfigPlugin.cs`、`AgentStarterSeeds/app-workflow-configurator/` |
| **Call API Mapping 空白 + get_unit_fields**：Setting 20 为 type **3** Api→DM 且 `IsBlankTargetField=0`；Call API UI 只初始化 type **4**，After Publish 只认 `IsBlankTargetField=true`，故 Before 空白。`get_unit_fields(347)`：347 属 TX 2387，Host 默认 2386。已修 unit 归属解析；提示词改为 Call API 必须 type 4 + response flag；type 3 预览带 WARNING。 | 需重启；已有 setting 20 需按 type 4 重建/更新 | `FormConfigPlugin.cs`、`FormConfigCommandDataTransferService.cs`、`V095` |
| **Parameter 配置（§21.3 的一部分）**：计划新增操作 `add_param {key,name,defaultValue?,batchLogDescription?}`（新建临时参数：文本、无数据库列，创建方式与编辑器 Add Temp Field 相同，调用平台字段服务 `CreateNewAppTransactionFieldExDto`，由平台分配唯一字段名并回读）和 `set_param {param,name?,defaultValue?,batchLogDescription?}`（改显示名、默认值、Mapping To Batch Log Description；`param` 为字段 ID、同一计划里的 add_param key 或精确名称）。重命名只改显示名，公式 / SQL 里用的字段标记不变；主键字段、名称重复、超长、不存在的参数均拒绝；`workflow_get_tasks_hierarchy includeParameters=true` 现在返回 `id:库字段名 "名称" [temp] [batchLogDesc] default=…`。应用顺序：先创建新临时参数 → 重新加载 → 在同一次保存里写入已有参数的修改（与编辑器保存同一路径）；中断后重试按 `param:<key>` 复用已创建的字段，不会重复创建。纯逻辑（预览与应用共用同一份代码）在参数模型上运行，不改平台 DTO。 | 已实现；80 个单元测试通过（含新增 5 个参数测试）；`V095` 已追加 `add_param` / `set_param` 的工具描述与 WORKFLOW PARAMETERS 提示词段（引号配对检查通过，**尚未重跑**）。**尚未在运行的应用里端到端验证**（尤其“新增临时参数后立即保存工作流”的写入路径）。**未做**：删除参数（需先检查公式 / SQL / 条件 / API / Batch 引用）、改类型 / 控件、添加内置表列、重置默认 Unit；创建 Workflow 的同一计划里加参数（现拒绝，需第二个计划，因为预览阶段还不知道新 Workflow 的默认参数） | `.../WorkflowConfig/WorkflowParameters.cs`、`.../WorkflowConfig/WorkflowChangeSet.cs`（`AddParam` / `SetParam`）、`.../Plugins/WorkflowConfigPlanPlugin.cs`（阶段 1b、写回）、`APP.BL.Tests/WorkflowConfig/WorkflowParameterOpsTests.cs` |
| **编辑器 Data Model 列不显示外部 Transaction 名**（缺陷修复） | 原因：服务端构建任务树时用的“Transaction 名称字典”不包含 Workflow 类型的 Transaction，所以指向**另一个 Workflow** 的外部任务名称为空。已改为包含所有类型（`AppTransactionCommandBL`）。 | 已改代码；**需重启应用后在编辑器里再看一眼**（2380 → 2381 的外部边应显示 2381 的名称） | `APP.BL/TenantBusiness/AppTransactionCommandBL.cs` |
| **批量收尾（v0.24）**：① 计划新增 
emove_param {param}（只允许临时参数或 UserDefined* 字段，与编辑器 Remove Field 同规则；本 Workflow 自己的命令（SQL / 公式 / 消息 / 字段 ID 属性）仍引用时拒绝 PARAM_REFERENCED，需先改引用；**其它 Workflow、Data Transfer 映射、Scheduler 的引用不检查**，预览里会提示；删除在 Workflow 保存成功之后，调用平台 DeleteFieldAndRefs，进度记账可断点续跑）；② dd_task 可创建类型 200/42/49/50/205/44/45/43/59（计划只配置 SQL；43/59 必须给**已存在**的 dataTransferSettingId，创建后其余设置仍需在编辑器里完成）+ set_binding {task,dataTransferSettingId}；③ 新工具 workflow_save_as（复制**已保存**的 Workflow 为新名字，平台单独确认，名称在目标 Application 内重复则拒绝）。 | 单元测试覆盖解析 / 引用查找 / 绑定校验；V095 已追加工具行与提示词块（未执行）；Apply 阶段 2b 删除、workflow_save_as 的平台调用**只编译通过，未在运行中的应用里验证** | WorkflowChangeSet.cs、WorkflowParameters.cs、WorkflowConfigPlanPlugin.cs |
| **命令详细配置与实测修复（v0.25）** | 新增 `workflow_get_one_task_config`（读一个命令的完整设置）与 `workflow_config_one_task`（对已存在命令按 Operation 编辑器的选项规则配置 SQL / 公式 / 数据传输与 API 绑定 / 消息 / 标志位；复用 Form 配置的命令服务；只更新，不建 / 不删 / 不改类型、名称、顺序、子项；平台展示前后差异并确认）。Data Transfer 绑定校验由“存在”收紧为“存在且属于本 Workflow”。`workflow_save_as` 修正：平台不返回新 Workflow，改为按名称在目标 Application 内查回 id；必须有目标 Application（与编辑器一致）。`workflow_apply_configuration_plan` 在用户确认之后再复核一次版本，确认期间 Workflow 被改则 `CONFLICT` 且不写入。历史里的工具记录改写为内部日志措辞，提示词禁止先用文字问 Apply。 | 已在运行的应用里实测通过：读结构 / 校验、加 SQL 任务、改名改 SQL、加 / 删参数（含引用保护）、Refresh 类型、43 缺 id / 假 id / 他人 setting 被拒、`workflow_config_one_task`、Save As（取消 / 确认，副本内容一致）、挂外部任务（Data Model 显示 Nightly load）、重排、Force Skip、摘除外部任务、确认期间改库触发 `CONFLICT`、拒绝运行 / 跨 Workflow 创建。未实测：Apply 连点保护、未保存修改时的 Save / Discard、43 / 59 绑定成功路径、`remove_task` 跨 Workflow 引用保护 | `WorkflowConfigPlanPlugin.cs`、`WorkflowConfigPlugin.cs`、`ChatHistoryBuilder.cs` |
| 单元测试 | 87 个通过（`dotnet test APP.BL.Tests --filter WorkflowConfig`）；含 `implemented` 工具清单必须等于插件实际注册工具的反射校验 | `APP.BL.Tests/WorkflowConfig/*.cs` |
| **未实现（planned）** | Parameter 编辑、除 200 / 42 以外 Operation 类型的配置、写入权限细化、（`workflow_get_where_used_by_other_workflows` 之外的）Scheduler / 菜单引用检查、运行 / 监控 / 日志工具、Host 导航、API / Query Pipeline、ID Map、Worker、增量、调度、知识包、前端入口、旧 Agent 退役 | 契约 `toolInventory` 逐项列出；Agent Prompt 明确禁止承诺 |

验证范围：后端编译、纯逻辑单元测试（含用开发租户 Workflow 2380 的真实命令数据做过一次克隆 / 版本 / 预演往返探测）、合并后 `V095` 的 SQL 语法解析检查、以及对开发租户最近两轮真实聊天的只读复盘；既有 Workflow 的写入路径已在运行中的应用里端到端验证（2380）；“新建 Workflow”和含 `create_workflow` 的合并 `V095` 尚未在运行中的应用里试运行（SQL 已做语法解析检查，未执行），也未验证任何外部系统。

**日期：** 2026-11-30

**建议显示名称：** App Workflow Agent

**默认 AgentCode / SkillKey：** `app-workflow-configurator`，按用户授权采用建议；显示名称为 App Workflow Agent。

**核心约束：** 新 Agent 必须在 **Agent Management** 中配置，使用现有共享 Agent 引擎和工具库体系。禁止继续发展独立的硬编码 Workflow Agent。

**适用范围：** Workflow Automation 全模块的配置、解释、检查、运行与排错；第三方应用（以 PLM 为例）的 API / Query 导入导出是重点业务场景，不是 Agent 的能力边界。

本文是开发设计，不是实施完成报告。文中明确区分“用户已确认”“按用户授权采用的设计默认值”“仓库已核实”“建议设计”“待提供资料”。建议工具、表和类名均不是现有能力承诺。用户已要求大部分后续选择按本文建议确定，余下问题批量提出；第 22 节集中记录采用的默认值与仍须由真实资料确定的事项，不能把未知外部能力当成已验证事实。

## 1. 目标与使用方式

用户希望通过自然语言，让 App Workflow Agent 配置完整的数据集成 Workflow，包括其依赖的 Provider API、源查询、目标表 / Transaction、转换规则、Data Transfer、Command 和 ID Mapping。

Agent 还必须掌握 Workflow 模块中全部受支持功能的用途、配置结构及后端执行语义，包括当前 / 外部 Transaction Task、组合与条件、Batch、Parameter、Windows Scheduler、菜单发布、运行记录、运行窗口、监控和日志。必须具备字段级知识与实际工具支持，不能仅会生成导入导出蓝图。完整模块审计、补充设计和验收要求见第 21 节。

交付结果必须是可以保存、重新读取、人工检查、在 Workflow Automation 中运行和监控的配置，不能只生成一段流程说明，也不能依赖 AI 在聊天中逐个产品执行 API。

给实施 AI 的顺序：

1. 先读第 2、4、5 节，明确用户约束和真实代码现状。
2. 按第 6～13 节实现工具、配置和运行契约；建议结构可以在遵守约束的前提下细化。
3. 按第 16 节分阶段实施，每阶段更新本文的状态和验证结果。
4. 以第 17 节验收，不得仅以“Agent 能回答”或“配置保存成功”判定完成。
5. 第 19 节记录历史决定，第 22 节汇总后续默认值和待提供资料；只批量讨论真实业务例外或缺少的事实，优先完成不依赖这些资料的开发。
6. 第 21 节是本次扩大范围后的必读内容；原第 6～18 节中的工具与计划必须结合它实施，不能只完成数据集成部分。
7. 第 23 节记录首批真实环境条件，尤其是 SQL Server 时间增量和无幂等 API 导出模式；它们应直接进入接口契约、状态机、工具与验收，不只作为环境备注。

## 2. 用户需求与已确认约束

### 2.1 已确认的业务需求

| 场景 | 用户要求 |
|---|---|
| API 导入（主要路径） | 配置外部 Provider API，按参数获取第三方数据，按预先定义的结构映射和转换规则写入本地表 / Data Model |
| Query 导入（次要路径） | 查询外部数据库；明确源、目标及转换规则；需要时创建目标表 |
| API 导出（主要路径） | 将 Transaction Form 数据按 Data Model → API Data Transfer 生成 Payload，通过配置的 API / Command 推送第三方 |
| Query 导出（次要路径） | 将本地数据按配置查询、转换并写入外部目标数据库 |
| 编排 | 把准备、查询、循环、路由、API 调用、转换、写入、引用修复和对账串成 Workflow |
| PLM 规模 | 上万个产品；产品采用若干 Template；Template 有多个 Tab；API 一次取得一个产品、一个 Template 的一个 Tab 数据 |
| 产品清单 | 先 Query 获取 Product ID、Template、Tab，形成 APP 本地 Product–Template–Tab 表 |
| 前置数据 | 先导入下拉菜单使用的 Entity 数据、图片和文件 |
| 引用 | 产品、Entity、文件等新旧 ID 可能不同，需要保存映射，并在引用写入前转换 |

### 2.2 用户已明确的架构决定

- **所有新 Agent 一律在 Agent Management 中配置。**
- **导入落库方式由每个 Pipeline 分别配置：支持直接写本地表，以及通过 Transaction 保存两种方式。** 用户已选择 Q6 的方案 C；不得强制所有导入使用同一种方式。
- **重复导入时的数据处理策略由每个 Pipeline 分别配置，主表和子表可以分别设置跳过、更新、新增、追加或范围内替换等规则。** 用户已选择 Q7 的方案 C；具体模式按目标层级定义。
- **源端删除的本地处理方式由每个 Pipeline 分别配置：默认保留，可选择停用或删除，并检查引用关系。** 用户已选择 Q7b 的方案 C；具体执行必须遵守配置范围和删除判定条件。
- **完整 Workflow 的配置变更采用整包预览、确认一次后应用；实际运行另行确认。** 用户已选择 Q10 的方案 A。包内 API、模型、映射和流程配置不逐项重复弹出确认；服务端验证批准范围及版本。
- **Workflow 支持手动、定时和外部 API / Webhook 三种启动方式。** 用户已选择 Q11 的方案 C。自动触发不依赖聊天；配置批准与运行授权分开，定时 / 外部触发使用单独批准的触发范围及运行身份，具体契约见第 12.6 节。
- **缺失 Entity、文件或产品等引用的 ID Mapping 时，按引用字段分别配置处理策略：失败、暂缓、跳过记录，或在目标允许时设空。** 用户已选择 Q8 的方案 C；缺失映射与重复 / 歧义映射必须区分，不能由此认定冲突处理策略已确认。
- **导入与导出分别配置为独立 Workflow，不实现自动双向同步及双方修改的自动协调。** 用户已选择 Q4 的方案 A；API / Query 的两个方向仍全部属于目标能力，导出所需的反向 ID 查找继续支持。
- **每个 Workflow 可选择全量或增量处理，两种模式均须支持。** 用户已选择 Q4b 的方案 B；源查询 / API 的实际增量能力需要验证，不自动把不完整增量结果用于删除判定。
- **Entity 数据和文件允许按对象类型配置规则，自动匹配并复用已有目标数据；匹配不唯一时报错。** 用户已选择 Q9 的方案 C。业务代码、源键或内容 hash 等匹配方式由相应对象规则明确指定，不默认仅凭名称合并。
- **Workflow 编辑器内和独立 Agent 聊天均提供入口，使用同一个 Agent Management 管理的 App Workflow Agent。** 用户已选择 Q3 的方案 A；相同 Agent 不等于强制共用聊天会话，作用域隔离见第 6 节。
- **Workflow Agent 通过共享工具一并配置 API、目标表 / Data Model、转换 / 引用映射、Data Transfer、Command 和 Workflow，负责完整集成链路。** 用户已选择 Q1 的方案 A；不要求用户提前手工建好依赖，首版不以调用其它专职 Agent 为前提。
- **首个正式可交付版本以 API 导入、API 导出、Query 导入、Query 导出四条路径全部完成为验收条件。** 用户已选择 Q2 的方案 A；允许内部按阶段开发，不得把单路径原型称为已满足首版要求。
- **Agent 覆盖 Workflow 全模块，而不限于数据导入导出。** 用户追加明确要求：理解前端 UI 与后端 BL，能够解释并配置所有受支持功能，支持运行、结果 / 日志查询，以及为用户打开 Workflow 运行和监控窗口。第 21 节定义具体范围和工具缺口。
- **复用其它 Transaction 的 Task 时默认引用原 Task，不自动复制，不擅自修改共享定义。** 用户已选择 Q15 的方案 A；明确要求修改时，将全部使用方及共享影响纳入同一配置包预览，仍遵守整包一次确认。
- **后续多数设计选择按本文建议采用，余下问题批量列出。** 用户明确要求减少逐项问答；默认值、例外及外部事实按第 22 节处理，不重复确认已确定内容。
- **首批环境与接口条件已批量确认：** Windows 后端、PLM 使用 SQL Server、允许 API 与直接 Query 读取、APP 与 PLM 均有独立测试环境；当前只有调用代码或样例；增量依据为可靠更新时间；PLM 写入 API 不具备幂等键及按唯一业务键查重两种能力；首次全量完成目标先压测再确定。答案及实施影响见第 23 节，不把这些用户提供条件写成已实测结论。
- 本任务先产出开发文档，再通过批量讨论完善。
- 当前未授权以本次文档任务直接实现业务代码、执行数据库迁移或连接 PLM 进行迁移。

### 2.3 按用户授权采用的技术设计默认值

- 使用持久化工作项和可恢复 Worker 承载大量 Product–Template–Tab 执行；先检查可复用设施，存储和类名可按项目规范调整。
- 建立通用 ID Mapping 服务和必要的持久化执行状态。
- 开发先打通可重复全量闭环，再实施已确认的增量能力；这是内部开发顺序，不是缩减首版交付范围。
- 配置层复用现有 `dryRun / confirmed / ask_user` 基础，整包确认的产品规则已确定；服务端计划及授权承接机制按第 14.2 节实施。
- 名称、权限、通用连接器架构、冲突处理及调度默认值集中见第 22.1 节。这些是依据用户总体授权采用的默认方案，不伪称用户对每个数值逐一作过选择。

## 3. 相关文档

- [SharedAgentEngine-Architecture.md](./SharedAgentEngine-Architecture.md)
- [AppConfigurator-AiAgent-Design.md](./AppConfigurator-AiAgent-Design.md)
- [ApiProvider-AiAgent-Design.md](./ApiProvider-AiAgent-Design.md)
- [ImportSetting-AiAgent-Design.md](./ImportSetting-AiAgent-Design.md)（JSON/API/Excel Import Setting Configurator；Path B Type 71 / Path C Type 66·76）
- [Agent-Integration-Playbook.md](./Agent-Integration-Playbook.md)
- [Agent-ExternalDll-Tools.md](./Agent-ExternalDll-Tools.md)
- [ToolNameConvention-ProviderLimits.md](./ToolNameConvention-ProviderLimits.md)
- [MyApplicationEditor-AiAgent-Design.md](./MyApplicationEditor-AiAgent-Design.md)
- [AppConfigurator-Commands-Knowledge-Plan.md](./AppConfigurator-Commands-Knowledge-Plan.md)
- [DataModelOperation-Help.md](../KnowledgeBase/UserGuide/DataModelOperation-Help.md)
- [commands-knowledge.md（现有 Operation Agent 知识种子）](../../AppAI.Web/AgentStarterSeeds/app-configurator/commands-knowledge.md)

以上文档可能包含旧命名或已变更的实现描述。实施时以现有代码、当前数据库结构及用户本轮确认的规则为准。特别是共享引擎文档中的历史 Controller 转发描述，不代表旧 Workflow Controller 已完成迁移。

## 4. 已核实的仓库现状

本次分析基于本地仓库静态阅读。未查询租户运行库，未验证迁移是否部署、Agent 是否启用、工具订阅是否存在，也未验证真实 PLM API。

### 4.1 旧 Workflow Agent 属于硬编码实现

相关文件：

- [WorkflowAutomationAgentBL.cs](../../APP.BL/WorkflowAutomationAgent/WorkflowAutomationAgentBL.cs)
- [WorkflowAutomationAgentController.cs](../../AppAI.Web/Controllers/WorkflowAutomationAgentController.cs)
- [WorkflowAutomationAgentPanel.tsx](../../AppReact/src/components/workflow/WorkflowAutomationAgentPanel.tsx)
- [WorkflowAutomationEditor.tsx](../../AppReact/src/components/workflow/WorkflowAutomationEditor.tsx)
- [workflowautomationagentsvc.ts](../../AppReact/src/webapi/workflowautomationagentsvc.ts)

已核实：

1. `SystemPrompt` 在 C# 中写死。
2. `DiscoverTools` 固定实例化 `WfAgentConfirmPlugin`、`WorkflowExplorerPlugin`、`WorkflowTaskBuilderPlugin`、`WorkflowSaverPlugin`。
3. 旧 Controller 直接调用 `WorkflowAutomationAgentBL.RunAgentAsync`，有独立会话和轮询。
4. Workflow 编辑器仍引用旧聊天面板，因此不能从“架构已弃用”推断“代码已移除或不再被调用”。
5. 上述 Agent 不由 Agent Management 的 Agent 定义及工具库订阅驱动。

历史迁移 [V019__AgentSkillSetHistory.sql](../../AppAI.Web/Migrations/V019__AgentSkillSetHistory.sql) 中存在 `tmpl-workflow-automation` 模板，主要是通用提示词。它与上述硬编码 Agent 不是同一实现，也不证明新体系已具有 Workflow Automation 完整配置工具。

**设计结论：新建受管理的 Workflow Agent；复用底层业务能力；旧 Agent 只作代码参考和兼容迁移对象。**

### 4.2 新 Agent 平台可以复用

- [GenericAgentBL.cs](../../APP.BL/AIAgent/GenericAgent/GenericAgentBL.cs)：接收 SkillKey，转入共享引擎。
- [SharedAgentEngine.cs](../../APP.BL/AIAgent/GenericAgent/SharedAgentEngine.cs)：共享 Agent 执行。
- [AppAgentToolLibraryBL.cs](../../APP.BL/TenantBusiness/AppAgentToolLibraryBL.cs)：工具库和订阅。
- [AppAgentToolRegisterBL.cs](../../APP.BL/TenantBusiness/AppAgentToolRegisterBL.cs)：工具加载与注册相关能力。
- [AgentSkillSetManagement.tsx](../../AppReact/src/components/aiskill/AgentSkillSetManagement.tsx)：Agent Management 配置界面。
- [SharedAgentChat.tsx](../../AppReact/src/components/aiskill/SharedAgentChat.tsx)：共享聊天界面。

新 Agent 的 Prompt、模型参数、Skills、工具订阅及排除项均应走这套机制。允许迁移脚本提供初始 Agent 数据，但运行时必须读取 Agent Management 中的配置；重复部署不能强制覆盖管理员修改过的 Prompt 和订阅。

### 4.3 能力盘点

| 能力 | 现有基础 | 缺口 |
|---|---|---|
| Provider / API 配置 | `ApiIntegrationConfigPlugin`，`api_cfg_*`，OpenAPI 工具 | 新 Workflow Agent 需订阅或使用共享服务 |
| API 运行 | `ApiProviderPlugin`，`api-provider-search/detail/execute` | 工具调用结果不等于持久化 Pipeline；需配置运行期绑定 |
| API 数据入库 | `JsonSchemaBL` 的 Schema、建表、脚本和响应写入 | 缺少完整受管理工具契约；需验证动态参数、复杂结构和 POST 查询 |
| Data Transfer | Form 配置工具支持类型 3 API → DM、类型 4 DM → API | 复杂转换、ID lookup、批量上下文和验证需增强 |
| 建表和建模型 | Managed App Builder 相关工具可建表、从表建 Transaction | 缺少明确的 API Schema → 表 / 主子模型组合工具 |
| DB → DB | `AppDatabaseTableImportBL`，DbToDb 编辑器 | 缺少完整配置型工具；反向导出需独立验证 |
| Workflow 运行 | `AppTransactionCommandBL`，组合、条件、批处理、日志 | 当前 Agent 工具覆盖不足；可靠恢复能力需补齐 |
| ID 转换 | DbToDb 外键映射 | 尚未发现覆盖 API / DB / Entity / File 的统一服务契约 |
| Entity / 文件迁移 | `APP.AgentPlugins.PlmImport` | 专用导入逻辑不能直接等同于通用资源连接器 |

主要实现：

- [ApiIntegrationConfigPlugin.cs](../../APP.BL/AIAgent/GenericAgent/Plugins/ApiIntegrationConfigPlugin.cs)
- [ApiProviderPlugin.cs](../../APP.BL/AIAgent/GenericAgent/Plugins/ApiProviderPlugin.cs)
- [FormConfigPlugin.cs](../../APP.BL/AIAgent/GenericAgent/Plugins/FormConfigPlugin.cs)
- [FormConfigCommandDataTransferService.cs](../../APP.BL/AIAgent/GenericAgent/Plugins/FormConfigCommandDataTransferService.cs)
- [JsonSchemaBL.cs](../../APP.BL/Integration/JsonSchemaBL.cs)
- [AppDatabaseTableImportBL.cs](../../APP.BL/TenantBusiness/AppDatabaseTableImportBL.cs)
- [AppActionAttributeDto.cs](../../APP.Components.Dto/UserDefine/AppTrans/AppActionAttributeDto.cs)
- [FkTableMappingDtos.cs](../../APP.Components.Dto/UserDefine/AppTrans/FkTableMappingDtos.cs)

### 4.4 必须处理的配置 / 执行契约问题

| 问题 | 静态证据 | 实施要求 |
|---|---|---|
| SQL 存储字段不一致 | 旧 `WorkflowTaskBuilderPlugin` 写 `ActionAttribute.SqlStatement`；执行器的 `ExcusteSqlStatmentActionWithRootValue` 读 `NotificationMessage` | 新工具统一走真实执行字段；必要时提供历史配置扫描和修复预览；不能只修改提示词 |
| 无对应实现的 ActionType | 旧提示词和 Explorer 宣称 83～86 可调用集成；当前 `EmAppTransactionCommandType` 与执行分支没有对应实现 | 从实际支持列表生成契约；拒绝未知类型；第三方调用使用已配置 Provider API |
| API 绑定缺失 | `ExecuteCommand_CallApiOperation` 依赖 `DataTransferSettingId`；旧 `create_task` 无该参数 | 配置和回读必须包含 Data Transfer、API Operation 及所属 Transaction |
| REST Import 名称与路径不符 | ~~类型 71 → 样本 JSON~~ **已修复**：ApiTableImportSetting → `FromAPIToDatabaseByParametersAsync`；`QueryParamMappingList` / `PathParamMappingList`（字段 id 或 Iteration KEY=`-1`）写入运行时 query/path；JsonFileTableImportSetting 仍走 `FromJsonToDatabaseByParameters` | 配置 Type 71 + Import Setting + 参数映射；Iteration 下可绑 `(Current Iteration KEY)` 或 `BatchLoopKeyMapToTransFieldId` 字段 |
| API 入库 GET 限制 | `FromAPIToDatabaseByParametersAsync` 在 Method=GET 时执行响应写入 | PLM 使用 POST 查询时不得静默跳过；通过新的明确导入契约处理读取响应，HTTP 方法与是否写入本地分开判断 |
| API 参数注册约束 | 同方法仅覆盖已存在的 path/query 参数键 | 配置验证参数目录和动态绑定，不能让 Agent 以为新增参数已生效 |
| 排序有多个字段 | 组合实际按 `ChildActionList.Sort` 执行；旧 update 只改 `ActionFlowOrder` | 新工具同步维护实际执行顺序，保存后验证重新读取顺序 |
| 外键映射缺失时原值透传 | `GetUpdatedValueFromFkTableMapping` 找不到映射时返回原值 | 新服务必须有显式 missing policy；不得默认把旧系统外键当成本地外键 |
| 旧确认只靠 Prompt | 旧任务写工具不校验已批准计划；确认回调异常还会返回 approved | 新工具复用共享平台确认机制，服务端验证预览版本与授权范围；异常不得当作用户同意 |

不要为了保留旧 Agent 而继续维护两套配置写入器。旧问题应在共享服务、新工具和兼容适配中修复。

### 4.5 不得混淆的方向

- `api_cfg_create_from_datamodel` 是“本地 Data Model → 创建 API”，不是“外部 API Schema → 创建本地 Data Model”。
- `api-provider-execute` 是一次调用能力，不是完整 API 导入 Pipeline 配置能力。
- 保存 Data Transfer 不等于已绑定到 Command；必须回读 `DataTransferSettingId`。
- BatchLog 有进度不等于服务重启后能恢复每个工作项。
- Agent 的 `WorkflowId` 共享上下文不等于 Workflow Automation 的持久化 RunId。
- Query 导入可用不等于外部数据库 Query 导出已经完整支持。

## 5. 目标架构与职责边界

```mermaid
flowchart TD
    A[Agent Management 中的 App Workflow Agent] --> C[GenericAgentBL / SharedAgentEngine]
    B[Workflow 编辑器中的共享聊天入口] --> C
    C --> D[Workflow 配置工具库]
    C --> E[API / 模型 / 数据集成工具库]
    D --> F[共享配置服务与现有业务 BL]
    E --> F
    F --> G[现有 Workflow / Command / API / Transfer 配置]
    F --> H[集成规则、路由、ID 映射与版本扩展]
    G --> I[Workflow 执行器及持久化 Worker]
    H --> I
    I --> J[Provider API / 源数据库 / 目标数据库 / 文件服务]
    I --> K[Run / WorkItem / Attempt / 对账结果]
```

### 5.1 三层分工

1. **Agent 层**：理解需求、发现配置、提出和预览变更、配置依赖、解释验证结果、按用户指示启动或处理批次。
2. **配置与工具服务层**：确定性校验、版本控制、保存和绑定、返回完整可回读配置；供 AI 工具和人工 UI 共同调用。
3. **运行层**：按已保存的配置批量执行；负责分页、限流、转换、数据与映射提交、重试、恢复、日志和对账。

每个产品 / Tab 的常规执行不得依赖 LLM。浏览器关闭、聊天结束和模型限额不应中止已启动的持久化批次。

### 5.2 保留现有 Workflow 模块作为配置主干

- Workflow、Command、ChildActionList、Provider、Data Transfer 等继续使用现有业务对象和 BL。
- 新设计的步骤 DSL 是工具的规范化输入输出，由适配器映射到现有对象；不得把 DSL 另存成与原有 UI 无关的第二套 Workflow。
- 对现有对象无法承载的运行策略、路由、版本、ID 映射等，新增扩展存储，并明确外键和删除生命周期。
- 不得为了本方案重建整套 Workflow 平台或引入未经评估的新编排框架。
- 第一版建议以现有树形组合和条件作为流程结构；真正的任意 DAG 编辑器不作为先决条件。产品 / Tab 数据依赖可先由路由依赖图编译成执行阶段。

### 5.3 产品特定逻辑

遵循 Integration Playbook：通用能力放平台 BL / BuiltIn 工具；PLM 特有表名、发现规则、专有文件接口等放 `APP.AgentPlugins.PlmImport` 或连接器适配层。Controller 不引用产品插件。

### 5.4 独立导入 / 导出 Workflow（用户已确认）

- 导入 Workflow 声明第三方来源和 APP 目标；导出 Workflow 声明 APP 来源和第三方目标。分别配置参数、Pipeline、路由、字段策略、触发器、版本和运行授权，可独立启动和重跑。
- 本设计不实现自动配对导入 / 导出流程、双边变更追踪、双方同时修改的字段合并、last-writer-wins 协议或自动双向循环同步控制。不要把这些当作隐含必做功能扩展开发范围。
- 单向写入仍遵守各 Pipeline 的写入 / 删除策略、更新字段白名单、必要版本前置条件和数据库并发约束；不因排除双向协调而允许静默写错目标对象。
- 正反向 ID 查询是跨系统对象寻址能力，不代表自动双向同步。导出可以通过同一明确命名空间读取导入建立的对应关系，也可捕获新远端 ID；目标范围及反向歧义按 ID Map 契约处理。
- 导入后的本地变更不会自动触发对应导出，导出后的第三方变化也不会自动触发对应导入。若用户分别配置触发器，按各自明确范围运行；系统不自动替用户配对触发，且仍须防止同一目标的并发写入冲突。
- 源端删除策略只影响当前 Workflow 声明的源 → 目标方向。反向删除传播必须由另一个独立导出 Workflow 明确配置，不能默认联动。
- 手动、定时、API / Webhook 启动仍支持；事件触发单向导入不等于启用双向自动协调。
- 全量或单向增量是读取范围策略，与是否双向独立；用户已确认每个 Workflow 可选择两种模式。增量来源、边界及进度契约见第 12.7 节。

### 5.5 完整链路配置职责（用户已确认）

App Workflow Agent 是本需求的统一配置入口，直接调用共享工具 / 业务服务，不把缺失依赖简单退回为“请先在其它界面配置好”。

| 发现的情况 | Agent 必须能完成的工作 |
|---|---|
| 缺少 Provider / API Operation | 读取注册的认证 / 环境引用，配置 Provider 和真实 API，验证参数和响应结构 |
| 缺少目标表 / Data Model | 从 API Schema、Query 结果元数据或源表结构生成建模计划，配置主从关系，纳入整包应用 |
| 已有可用目标 | 查找、验证并复用；需要改字段 / 类型时生成明确差异，不重复建表 / 建模型 |
| 缺少转换或引用规则 | 配置字段转换、Entity / File 复用、ID Map 和各字段 missingPolicy |
| 缺少 Data Transfer / Command | 创建所需请求 / 响应映射，绑定真实 API / Transaction 和 Command |
| 缺少编排和启动配置 | 创建 Pipeline、路由、Workflow、参数及触发器，应用后回读和验证 |

- 配置创建遵循依赖顺序，统一纳入一次整包预览；模型生成的真实 Field ID 等通过服务端临时键解析传递给映射 / Command，不要求用户手工抄写。
- 限定为完成当前集成目标所需的相关配置，不扩展为任意应用编辑或全平台管理。新建数据源的管理权限、认证凭据和业务语义不能由 Agent 编造；缺失的注册引用 / 必要需求应向用户说明。
- 复用受管理 API / App Builder / Form Agent 所使用的工具或共享服务，不需要启动这些 Agent 的聊天或 agent_call。现有 HostContext 限定的工具若不适合跨依赖对象配置，增加作用域明确的包装工具，不能解除原工具的隔离检查。
- 新工具不复制底层建表 / Form / API 写入逻辑；Schema / Query 建模统一复用计划、DDL、Transaction 和字段保存服务。
- 工具确实不支持某项依赖时返回具体 capability error 并阻止该路径被报告为可运行，不生成只有名字的占位 API、模型或步骤。
- 未来若新增 Agent 协作，作为另行设计，不是本需求的验收前提；不得因已有专职 Agent 而省略本 Agent 的必要工具覆盖。

## 6. Agent Management 集成

### 6.1 建议的 Agent 定义

| 配置项 | 建议 |
|---|---|
| Display Name | App Workflow Agent |
| AgentCode / SkillKey | `app-workflow-configurator` |
| ExecutionMode | Interactive；配置时复用共享 `ask_user` |
| 可见性 | Agent Management 可见、可编辑和 Test Run；独立 Agent 聊天及 Workflow 编辑器内入口均提供（用户已确认），导航沿用现有 Agent 菜单 / Chat Management 机制 |
| HostContext | 可选；Workflow 编辑器传入，独立聊天通过工具选择 Workflow |
| 私有执行循环 | 不新增；使用 SharedAgentEngine |
| 多 Agent | 用户选择通过共享工具完成完整链路；首版不依赖其它专职 Agent 协作 |

建议新库：

| LibraryKey（建议） | 职责 |
|---|---|
| `platform-workflow-config` | Workflow、步骤、条件、循环、路由绑定、校验、预览 |
| `platform-data-integration-config` | API/Query Pipeline、结构转换、ID Mapping 和资源配置 |
| `platform-workflow-runtime` | 运行预览、启动、状态、失败列表、重试、恢复、取消和对账 |

复用现有 `platform-api-integration-config`、`platform-api-provider` 和必要的元数据发现工具。模型创建和 Form 配置通过共享服务包装成适合此 Agent 的作用域工具；不要盲目订阅整个 App Builder 工具集合，引入无关删除能力和过多工具。

实施者应输出最终的 library / tool / exclusion 矩阵，并检查规范化后的工具名无冲突。工具命名遵守项目 `ToolNameConvention-ProviderLimits.md`；新工具统一使用短的字母、数字、下划线名称。

### 6.2 HostContext 建议契约

```json
{
  "surface": "workflow-automation",
  "mode": "workflow-configurator",
  "workflowTransactionId": 1200,
  "saasApplicationId": 12,
  "selectedCommandId": 501,
  "runId": null,
  "configurationRevision": "rev-7"
}
```

- 示例 ID 仅演示结构，不得在实现、Prompt 或种子中用作真实业务 ID。
- Tenant / Company / User 从服务端身份解析，不信任模型或前端传来的租户声明。
- HostContext 绑定 Workflow 时，工具显式 ID 冲突必须报错；创建相关模型等跨对象操作需检查应用范围。
- 独立入口没有 HostContext 时，先列举 / 选择 Workflow；支持创建新的 Workflow 及其根组合命令。
- 切换 Workflow 必须更新会话作用域，不能把旧页面对象带入新页面。

### 6.3 UI 集成和旧入口迁移（双入口已确认）

1. 参考 `ConfiguratorAgentDock` / `SharedAgentChat`，新增或适配 Workflow 共享聊天入口。
2. Workflow 编辑器入口和 Agent Management 入口使用相同 SkillKey、工具契约和权限规则。
3. 显示已保存的配置摘要、未保存页面变更提示、Reload 操作和运行进度链接。
4. 防止旧页面草稿在 Agent 保存后覆盖服务器新版本；存在未保存修改时允许明确 Reload 或先保存，不能自动覆盖。
5. 沿用 `IsAiConfigured` 及页面已有配置权限 / 管理员规则；AI 隐藏不影响已配置 Workflow 的非 AI 运行。
6. 新入口验证完成后，停止从该入口调用旧专用 Agent。旧 Controller / Panel 的移除范围在兼容审计后决定，不擅自删除可能仍有调用方的 API。

### 6.4 双入口的具体行为

| 入口 | Workflow 上下文 | 配置写入后的表现 |
|---|---|---|
| Workflow 编辑器内 | 传入当前已保存 Workflow、选中 Command、应用和配置版本；新建尚未保存时先通过创建契约取得真实身份，不能用虚构 ID 调用工具 | 展示已修改版本和 Reload 提示；处理页面未保存修改，禁止静默覆盖 |
| 独立 Agent 聊天 | 没有页面默认 Workflow 时，通过工具列举并选择已有 Workflow，或创建新 Workflow；明确显示本次配置对象 | 返回 Workflow 标识、配置摘要及现有编辑器导航链接，便于打开检查 |

- 两入口使用同一 SkillKey、受管理 Prompt、Skills、库订阅、工具排除项和共享引擎；不按入口复制两份 Agent 定义，也不保留编辑器专属硬编码 Prompt。
- 会话按租户 / 公司、用户和 Workflow 作用域隔离；编辑器的 Workflow A 会话不能在用户切到 Workflow B 后继续对 A 或 B 产生未察觉的写入。
- “同一个 Agent”不要求自动共用同一份对话历史；若提供继续已有会话，先校验身份、Workflow 和版本，更新 HostContext 并清楚展示当前对象。
- 独立聊天可以进行跨对象依赖配置，但工具服务仍按所选 Workflow / 应用的批准范围校验；切换配置目标后旧的包计划和授权不能自动沿用。
- 导航地址采用项目现有路由 / 链接辅助工具，不在设计阶段硬编码假定 URL。两入口都能打开 Run / WorkItem 监控和对账结果。
- 两入口读取同一服务端配置及版本，遵守同样的一次整包确认规则；入口切换不绕过运行的单独授权。
- 运行中的持久化 Run 与入口无关；关闭任一聊天或页面不取消批次。

## 7. 配置领域与持久化设计

### 7.1 必须能够配置的对象

| 对象 | 关键内容 |
|---|---|
| Workflow Definition | 稳定 workflowKey、名称、参数、根命令、配置版本 |
| Step / Command | 稳定 stepKey、父级、排序、真实动作绑定、条件、输入输出、错误策略 |
| Integration Pipeline | 方向、transport、源 / 目标、落库方式（table / transaction）、主表 / 子表独立写入策略及匹配键、转换、引用规则、资源策略 |
| Route | 按 Template / Tab / 版本等匹配 API、Pipeline 和目标模型 |
| WorkItem Source | 源查询、参数、稳定唯一键、分页和清单快照策略 |
| Sync Policy / Checkpoint | Workflow 的 full / incremental 模式、各源 / Pipeline 的增量适配、初始化、窗口及已提交进度；与单次 Run 的分页恢复分开 |
| ID Mapping Namespace | 来源 / 目标系统实例、对象范围、主键格式、缺失和冲突策略 |
| Run Policy | 页大小、并发、限流、超时、重试、事务边界、失败阈值 |
| Trigger | manual / schedule / api / webhook、启用状态、允许参数及范围、运行身份、预授权、版本绑定、幂等与重叠运行策略 |

对象用 stable key 支持幂等配置。新旧数据库自增 ID 不作为可移植蓝图中的唯一引用；保存时先解析 key，返回实际 ID。

### 7.2 建议扩展存储

下列是逻辑实体，不要求机械创建所有同名表。开发前调查现有表是否可复用；最终迁移必须说明为什么新增或扩展。现有 Workflow 配置不能被复制成独立主存储。

| 逻辑实体（建议名） | 用途 |
|---|---|
| `AppIntegrationPipeline` | 保存 transport、方向、源目标、转换及引用策略；引用现有 API / Import / Transfer 配置 |
| `AppWorkflowIntegrationRoute` | Workflow + Template/Tab 匹配条件 → Pipeline / API / 目标模型 |
| `AppWorkflowIntegrationRevision` | 现有 Workflow 的版本元数据与不可变运行快照；关联配置哈希 |
| `AppWorkflowIntegrationRun` | 批次范围、参数、配置快照、状态、统计、发起人和时间 |
| `AppWorkflowIntegrationWorkItem` | 每个产品 / Tab 或独立数据单元的持久化状态、依赖、租约和结果引用 |
| `AppWorkflowIntegrationAttempt` | 每次尝试、错误、请求关联号、响应摘要 / 存储引用 |
| IntegrationCheckpoint（逻辑实体） | 保存各增量流的已提交边界、初始化状态和兼容性签名；与 Run 窗口及工作项结果关联，按现有存储可复用性决定最终表结构 |
| Trigger / TriggerReceipt（优先复用现有存储） | 三种启动方式的配置和授权、调度到期 / 事件接收记录、去重及 Run 关联；先调查现有 Scheduler、API、Webhook 配置是否可扩展 |
| `AppIntegrationIdMap` | 跨批次的业务对象新旧 ID 对应关系 |
| `AppIntegrationPendingReference` | 延迟外键引用及其修复状态 |

对现有 `AppBatchLog` 和 Workflow Monitor 做关联和汇总适配。新增工作项明细不能只藏在另一个 UI 中，使现有 Workflow 显示“成功”而内部批次仍失败。

大响应、文件和原始数据使用受管理的存储引用及保留策略；不要把全部响应放在聊天上下文或每条日志中。

### 7.3 规范化配置示例

以下是建议工具输入，**不是现有 AppActionAttributeDto 字段，也不是可直接导入的生产配置**。

```json
{
  "schemaVersion": 1,
  "workflowKey": "plm-product-import",
  "parameters": [
    { "name": "sourceSystemKey", "type": "string", "required": true }
  ],
  "steps": [
    { "stepKey": "resources", "kind": "pipeline", "pipelineKey": "plm-resources" },
    { "stepKey": "catalog", "kind": "query_to_work_items", "workItemSourceKey": "product-template-tab" },
    {
      "stepKey": "tabs",
      "kind": "for_each_work_item",
      "workItemSourceKey": "product-template-tab",
      "children": [
        { "stepKey": "route", "kind": "route", "routeSetKey": "plm-tabs" },
        {
          "stepKey": "import",
          "kind": "pipeline",
          "pipelineFrom": "route.pipelineKey",
          "inputs": {
            "productId": { "from": "item.sourceProductId" },
            "templateId": { "from": "item.sourceTemplateId" },
            "tabId": { "from": "item.sourceTabId" }
          }
        }
      ]
    },
    { "stepKey": "references", "kind": "resolve_references" },
    { "stepKey": "reconcile", "kind": "reconcile" }
  ]
}
```

适配器需要声明哪些 kind 可映射到现有 Command，哪些是新增的集成运行操作。新增运行操作必须同时具有服务端执行实现和可回读 UI 表达，不得借用未经实现的数字 ActionType。

## 8. 工具契约

### 8.1 通用返回和写入约定

所有新工具应返回结构化结果，避免只返回“Saved”。建议最小形态：

```json
{
  "ok": false,
  "mode": "preview",
  "needsConfirmation": false,
  "configurationRevision": "rev-7",
  "data": {},
  "errors": [
    {
      "code": "MAPPING_MISSING",
      "path": "routes.bom.fields.colorId",
      "message": "Required identity mapping is missing.",
      "retryable": false
    }
  ],
  "warnings": [],
  "nextActions": []
}
```

约定：

- `dryRun=true`：不修改配置、不写业务数据、不发远端变更请求。
- 配置预览与连接测试分开。`workflow_preview_run` 只使用保存样本 / 模拟数据；真实取样走显式命名的测试工具，说明会访问外部系统。
- 写工具沿用 `confirmed` 模式；权限、对象范围、版本和必要参数必须由服务端验证，不能只靠 Prompt。
- 完整配置由配置包服务承接一次确认，包内共享服务调用继承该包的有效授权范围；不得让 Agent 对每个子工具再调用一次 ask_user，也不得以模型传入 confirmed=true 冒充已批准配置包。
- 配置更新携带 `expectedRevision`，冲突时返回差异并要求重新读取。
- 映射集合的更新语义必须明确：省略=保持；`[]`=清空；提供数组=完整替换。若支持 patch，应使用不同显式参数。
- 每个写工具返回 stable key、实际 ID、变更摘要和绑定状态；保存后可通过读取工具得到相同语义。
- Pipeline 写工具接收并回读主表 / 子表独立的 `writePolicies`，包含目标 Unit / 表、mode、matchKeys、updateFields、parentScope 等；不能只用一个全局 overwrite 布尔值表达重复导入策略。
- Pipeline 写工具同时接收并回读 `sourceDeletionPolicy`，包括 keep / deactivate / delete、删除证据来源、作用范围、停用字段映射和引用处理规则；省略时默认 keep。
- 错误不以“已成功创建”掩盖部分失败。跨对象操作无法原子提交时记录每个对象状态和续作 token，支持幂等继续。
- 密钥、连接串、完整文件内容不得进入工具输出或聊天；只使用已有 Provider / DataSourceRegisterId 和服务端密钥引用。

### 8.2 Workflow 配置工具

配置侧保持 12 个工具。增删任务、改顺序、参数、发布菜单、删除整个 Workflow 都是 `workflow_plan_configuration` 里的操作，不再各做一个工具。

| Tool | 作用 |
|---|---|
| `workflow_get_module_and_task_config_guide` | 模块说明、Operation 类型、陷阱、工具清单。以后用 `section=feature` 和 `section=builtin_parameters` 承载功能帮助与可加为参数的内置字段 |
| `workflow_list_workflows` | 按应用、名称列出 Workflow |
| `workflow_get_tasks_hierarchy` | 一个 Workflow 的任务树、孤儿命令、版本；`includeParameters=true` 时带参数 |
| `workflow_validate` | 按执行器契约校验已保存的 Workflow |
| `workflow_get_where_used_by_other_workflows` | 哪些其它 Workflow 通过外部边调用本 Workflow 的任务 |
| `workflow_get_one_task_config` | 一条已有任务的完整设置 |
| `workflow_config_one_task` | 改一条已有任务的详细设置。不新建、不删除、不改类型和顺序 |
| `workflow_plan_configuration` | 生成配置计划，不写入 |
| `workflow_get_configuration_plan` | 查看计划状态和预览 |
| `workflow_apply_configuration_plan` | 用户确认后应用计划 |
| `workflow_save_as` | 把已保存的 Workflow 复制为新名字 |
| `request_workflow_reload` | 通知打开的编辑器重新加载 |

已有计划操作：`create_workflow`、`add_task`、`rename_task`、`remove_task`、`reorder`、`attach_task`、`detach`、`attach_external`、`detach_external`、`set_edge`、`set_sql`、`set_binding`、`add_param`、`set_param`、`remove_param`。

已经写进 `workflow_plan_configuration`、确认后才执行的操作：`publish_to_menu`（把这份 Workflow 加到它已经所属的 Application 菜单；不能把它改挂到另一个 Application）、`upsert_start_trigger`（创建 Windows 计划任务，以后启动这份 Workflow；不会立刻开跑；任务名只允许字母、数字、空格、连字符、下划线）。以后才加进同一计划、这次不写程序的操作：`bind_task_inputs_outputs`、`set_task_record_context`、`upsert_pipeline_routes`、`set_full_or_incremental_mode`、`reset_parameter_unit`、`delete_workflow`。`delete_workflow` 在计划里只生成删除提议，apply 之后才删除这份 Workflow 配置；运行记录和别人拥有的任务定义不删。

父子关系和整包修改放在同一次 `changesJson` 里，不拆成几十次独立调用。

### 8.3 数据集成和模型工具（建议）

| Tool | 实现路线与关键参数 |
|---|---|
| `integration_get_contract` | 返回 Pipeline Schema、支持的 transport / direction、类型转换函数、ID policy、写入模式 |
| `integration_get_pipeline` | 读取完整源目标、API / Import / Transfer 绑定、转换和版本 |
| `integration_upsert_api_import` | Provider / Operation、path/query/header/body 绑定、响应根节点、sinkMode（table / transaction）、对应目标表 / Transaction、写入策略、转换、ID 捕获、分页 |
| `integration_upsert_api_export` | 本地 Transaction / 数据集、Data Transfer、API Command、Payload、响应 ID 捕获、外部幂等 / 查询确认能力及证据来源；首批能力标记为无幂等键 / 无 API 业务键查重，支持操作账本与人工证据解决，不能据此拒绝所有导出配置 |
| `integration_upsert_query_transfer` | sourceDataSourceRegisterId、targetDataSourceRegisterId、参数化 SELECT、本地导入的 sinkMode 及目标表 / Transaction、列映射、转换、主键捕获、事务策略；支持两个方向 |
| `model_plan_from_api` | Operation / Schema / sampleRef、目标应用、表命名、类型覆盖、数组和主子关系；返回结构差异，禁止直接写 DDL |
| `model_apply_from_api_plan` | planRef、expectedRevision、confirmed/dryRun；复用建表 / 模型共享服务，返回实际 table / unit / field ID 对照 |
| `model_plan_from_query` / `model_apply_from_query_plan` | 由注册数据源上的受控 Query / 源表元数据生成并应用目标表 / 模型计划；复用 API 建模相同底层服务，仅源结构发现不同；同样纳入配置包 |
| `mapping_upsert` | 字段来源、目标、类型、转换链、引用命名空间、每个引用字段的 missingPolicy（fail / defer / skip_record / set_null）、作用记录层级、暂缓终止条件及错误策略 |
| `mapping_preview` | 有界样本，返回每字段转换前后和错误定位 |
| `identity_map_configure` | 对象范围、键格式、唯一性、捕获来源、正反查找和冲突策略 |
| `identity_map_lookup` | 批量键、命名空间、方向；分页 / 有界结果，返回 missing / ambiguous |
| `resource_import_configure` | Entity / File 连接器、源选择、各对象类型的 matchRules / 复用范围 / 无匹配处理、目标服务、内容校验、共享更新策略与映射捕获；歧义必须报错 |
| `integration_list_objects` | 已配置 Pipeline、路由、映射、目标模型和资源配置的可选项目录 |

新增工具应包装并复用现有 BL。现有 `api_cfg_*` 继续负责 Provider / Operation；不要在 `integration_upsert_api_import` 内悄悄创建一个缺少认证和真实 URL 的 API 空壳。

模型创建须验证用户提供 Schema / 多个样本 / 元数据的一致性，允许覆盖长度、精度、nullable、主键和关联。已有目标表时返回复用 / 修改 / 新建计划，不得默认 drop/recreate。建模是配置期操作，不是每个产品执行时反复建表。

### 8.4 运行、调度和窗口工具

`workflow_list_runs`、`workflow_get_run`、`workflow_open` 已有程序，范围写在表里。其余还没有程序。运行中的停止、继续、重试失败工作项、认定未知远端写入，都放进 `workflow_change_run` 的 `action`，不各做一个工具。

| Tool | 关键契约 |
|---|---|
| `workflow_get_scheduler` | `section=capabilities` / `status` / `triggers` / `trigger_matches`。能力、健康、启动触发器、某次触发会命中什么。不返回认证密钥，不创建 Run |
| `workflow_preview_run` | 用样本演练一次运行，展示步骤、SQL / Payload 和预期写入。不创建 Run |
| `workflow_start_run` | 先给出这一次的配置版本、参数、全量或增量、范围和影响。用户确认后才启动，返回 RunId。不另做运行计划工具 |
| `workflow_list_runs` | 已实现：列出已有批次日志（批号、状态、起止时间）。不含表单数据、工作项、检查点 |
| `workflow_get_run` | 已实现：按批号或最新一条读取批次日志的状态和时间。没有 record / logs / checkpoints 分段，也不返回表单数据 |
| `workflow_list_run_work_items` | 一次运行里的工作项（例如一个产品的一个 Tab），不是 Task |
| `workflow_open` | 已实现：`view=editor` / `monitor` / `logs`（monitor 和 logs 都打开执行监视器）。没有单独的 run form。只打开窗口，不执行 |
| `workflow_change_run` | `action=cancel` / `resume` / `retry_failed_items` / `resolve_unknown`。cancel 只请求停止，不撤销已完成的写入。`retry_failed_items` 只重试已失败的工作项。`resolve_unknown` 凭证据认定某次远端写入是成功、未执行，或仍未知 |
| `integration_reconcile` | 数量、关键字段、悬空引用、缺失映射、文件完整性检查；输出持久化报告引用 |

运行工具不把长任务挂在一次 LLM tool call 或 HTTP 请求上等待完成。Agent 可查询进度，但 Worker 与聊天会话生命周期独立。

## 9. API、Query 与 Data Transfer 执行设计

### 9.0 每个 Pipeline 的落库方式（用户已确认）

API 导入和 Query 导入均支持在 Pipeline 中选择 `sinkMode`。下列字段名是建议契约，最终 DTO 应保持相同语义。

| sinkMode | 目标及执行方式 | 校验 / 预览要求 |
|---|---|---|
| `table` | 指定本地目标数据源、表、列和写入策略；通过集成写入服务直接写表 | 执行 Pipeline 转换、引用映射及数据库约束；明确展示不执行 Transaction 的公式、校验和保存逻辑 |
| `transaction` | 指定目标 Transaction、Unit 和 Field 映射；构建 FormData 并调用现有 Transaction 保存业务服务 | 按现有服务契约执行公式、校验和保存业务逻辑；预检后台执行是否支持该模型及其必要上下文 |

- 两种方式可在同一 Workflow 的不同 Pipeline 中混合使用，例如 Entity 暂存直写表、产品通过 Transaction 保存；这是能力示例，不是强制默认。
- 创建 Pipeline 时必须明确落库方式。Agent 可以提出推荐并纳入配置预览，但不得在用户不知情时默认绕过 Transaction 业务逻辑。
- `transaction` 模式不能先直写表再声称已完成模型保存；也不能仅以创建了 Transaction 元数据作为已走模型保存的证据。
- Transaction 保存不依赖打开浏览器表单；使用服务端身份、字段上下文和真实保存返回值。若依赖仅前端可用的操作，应在验证阶段报出具体限制。
- 新 ID 从所选写入服务的实际保存结果取得，随后按第 10 节提交 ID Mapping；校验 / 保存失败不得生成成功映射。
- 不同落库方式可能有不同的 upsert / 子表替换支持范围；`integration_get_contract` 必须返回能力矩阵，不支持的组合在运行前拒绝。
- Query 导出到外部数据库仍使用外部目标写入契约；本地 Transaction 保存方式不自动意味着支持调用第三方应用的业务保存服务。
- 修改已有 Pipeline 的落库方式是语义变更，需要重新预览、验证和生成版本；在途 Run 继续使用原配置快照。

### 9.0.1 每个 Pipeline 的重复导入策略（用户已确认）

同一 Workflow 内的不同 Pipeline 可以使用不同策略；一个 Pipeline 的主表及每个子表 / 孙表也应分别配置。下列模式是建议规范化契约，实施时需列出 table / transaction 两种落库方式的实际支持矩阵。

| 层级 | 建议模式 | 语义 |
|---|---|---|
| 主表 | `insert_missing` | 按匹配键仅新增不存在记录，已有记录跳过 |
| 主表 | `upsert` | 按匹配键更新已有记录，并新增不存在记录 |
| 主表 | `update_existing` | 只更新已匹配记录；未匹配记录按显式策略报错或跳过 |
| 子表 / 孙表 | `append` | 保留已有明细，追加新的源明细；技术重试仍按源明细键 / 幂等键去重 |
| 子表 / 孙表 | `upsert` | 在所属父记录范围内按源明细键匹配并更新 / 新增 |
| 子表 / 孙表 | `replace_within_parent` | 用本次完整输入替换指定父记录和指定集合范围内的明细，禁止扩展为全表清空 |

- mode 不以“追加”“覆盖”等模糊文案直接执行。工具须展示规范化语义、目标层级、匹配键、影响范围和缺失记录策略。
- 匹配键优先使用已有 ID Map 对应的源键或已确认的业务唯一键；子表键必须包含父记录范围。重复 / 不唯一匹配必须报错，不任取一条。
- `upsert` 要声明允许更新的字段以及省略字段、显式 null 和目标本地维护字段的处理规则，不能默认覆盖所有字段。
- 主记录跳过时，子表是否继续导入由 `processChildrenWhenParentSkipped` 等显式选项定义；不能把跳过父表自动解释为跳过整个产品。
- `append` 必须区分同一工作项重试、同一源明细再次同步和业务上刻意新增一条明细；如确需每批新增，应显式提供业务批次 / 事件键，不能把网络重试当成新增事件。
- `replace_within_parent` 仅在已取得完整且验证成功的输入后执行；分页中断、未知响应或源数据获取失败不得触发清空。空响应的替换语义需要独立配置并纳入预览。
- 替换已有明细前检查外部引用和 ID Map；能保留稳定 ID 时优先复用，必须重建时更新映射及引用，受约束且无法安全处理时拒绝执行。
- 替换范围内的移除是该模式明确表达的行为，需纳入配置预览及运行授权。全量清单差异导致的“源端已删除 → 本地同步删除”使用第 9.0.2 节的独立策略，不能因支持 replace 就默认开启。
- 所有策略与 Pipeline 一起版本化、验证、预览及回读；不得只存在于 Agent 对话中。

### 9.0.2 源端删除的本地处理策略（用户已确认）

每个 Pipeline 独立配置 `sourceDeletionPolicy`，默认 `keep`。同一 Workflow 中可混合不同策略。

| mode | 语义 | 必要配置 |
|---|---|---|
| `keep` | 源端记录已删除时，保留本地业务数据 | 仍可在对账中报告源端缺失，不自动移除本地记录或 ID Map |
| `deactivate` | 保留本地记录，按已配置字段 / 业务操作标记停用或软删除 | 明确状态字段、目标值、原状态保留及恢复规则；transaction 模式走相应业务保存服务 |
| `delete` | 删除明确映射到已确认源端删除对象的本地记录 | 检查引用、共享对象及目标权限；使用所选 sink 的删除契约，不绕过 Transaction 删除规则 |

- 删除证据来源必须明确：成功完成且覆盖同一同步范围的权威全量清单，或连接器声明可靠的删除事件 / tombstone。普通增量查询中没有出现的记录不代表已删除。
- 产品筛选、权限收缩、API 404、临时空响应、分页失败、限流、超时或路由变化不能单独触发删除。连接器确有可靠的 404 删除语义时，须显式配置并验证对象范围和权限上下文。
- 用清单差异识别删除时，持久化同步范围和完成标记；枚举未完整成功前，不执行本轮差异删除。查询 / 筛选范围变化不能把原范围内未覆盖的数据视为删除候选。
- 只处理本 Pipeline 所属源系统实例、对象命名空间和同步范围管理的数据；不能删除本地人工创建、其它 Pipeline 管理或已脱离同步管理的数据。
- 删除预览列出记录数量、范围、引用影响和阻塞项；源数据保留策略异常或候选数量明显偏离基线时，可按配置阈值停止并要求核对。
- 停用 / 删除前检查主从关系、跨产品引用及 Entity / File 是否共享。默认阻止造成悬空引用的操作，不自动级联删除其它业务对象或共享资源；需要级联时必须有显式规则和影响预览。
- 删除使用现有目标服务能力：table 模式通过受控删除服务，transaction 模式通过实际业务删除服务；若目标不支持所需停用 / 删除语义，在配置验证时拒绝。
- 已执行的删除 / 停用与 Run、WorkItem 和源删除证据关联；保留 ID Map 的 tombstone / 状态及审计，避免重试重复删除、复用旧 ID 或遗失历史对应关系。
- 源记录重新出现时采用重新激活、重建还是报错，需在策略中显式定义；不得继续使用指向已删除目标的映射作为有效引用。
- 本节确认的是功能及默认行为，不代表本次文档讨论已授权实际删除。执行沿用已确认配置、预览范围和运行授权。
- 本地删除如需向第三方传播，必须在独立导出 Workflow 中配置删除操作、目标支持及授权，不因本节确认而自动启用；不开发自动双向删除协调，第三方能力见 Q12。

### 9.1 API 导入

```text
工作项 + 运行参数
  → 解析 API Operation / Provider
  → 绑定 path / query / header / body
  → 请求、分页、验证响应
  → 可选原始响应 staging / 存储
  → 解析 Schema、展开目标数组、类型与结构转换
  → 批量解析引用 ID
  → 写入目标表 / Data Model
  → 捕获业务记录新 ID、保存映射
  → 提交工作项结果
```

- 支持 GET 和 POST 查询响应导入；不要以 HTTP 方法直接决定是否处理返回数据。
- 支持 response root path、主表 / 子表 / 孙表、空响应、缺少字段和错误响应体。
- 明确空 TAB 表示“无数据”“清空目标”或“跳过”，不允许自动猜测。
- API 分页可为 page/size、offset/limit、cursor、next link；必须有终止条件、最大保护值和重复游标检测。
- 如果取完所有页才能认定一个 Tab 完整，应在 Pipeline 中声明原子范围和 staging 策略。
- 复用 `JsonSchemaBL` 的可用解析和写入基础，但不以保存的 `JsonSampleData` 作为生产实时响应。

### 9.2 API 导出

```text
加载指定本地 Transaction FormData / 数据集
  → 执行转换、反向引用 ID 查找
  → 按 Data Transfer 构建 path/query/header/body
  → 预验证 Payload
  → 按已验证的写入可靠性策略提交第三方（首批 PLM 无幂等键 / API 业务键查重）
  → 解析业务状态及响应新 ID
  → 更新本地导出状态和可正反查询的 ID Mapping
```

已有基础：`upsert_data_transfer` 支持类型 4；`InternalCode` 在现有契约中表示 API Operation ID 字符串，读取后派生 `TargetApiOperationId`。新包装工具应暴露清晰的 `apiOperationId` 并在适配层转换。

`CallApiOperation` 类型 59 依赖 Command 的 `DataTransferSettingId`。类型 43 Execute Data Transfer 和类型 59 Call API 不能仅凭显示名称混用；按实际执行路径绑定并测试。

区分 create / update / delete 的 API 和响应成功判定。HTTP 200 不必然代表业务成功。第三方异步返回 JobId 时需要独立轮询状态，不能立即标记业务对象导出完成。

**首批 PLM 的已知限制：** 用户选择 7C，API 不支持幂等键，也不能按唯一业务键查重。仍须交付 API 导出，但默认使用持久化导出账本、提交前记录尝试、成功响应捕获远端 ID，以及 `UnknownOutcome` 隔离；无明确结果时不自动重发。可调查经授权的 PLM 数据库只读核对是否能提供唯一证据，但不能把“允许 Query 读取”自动当作具备可靠查重能力。无法自动核对时提供人工证据解决入口，详见第 12.4、23.2 节。

### 9.3 Query 导入 / 导出

- Source 和 Target 各自绑定已有的租户 DataSourceRegisterId。
- Source Query 必须参数化；目标表 / 列名按注册元数据验证并由数据库适配器引用，不能把不受控标识符直接拼 SQL。
- 跨数据库连接采用有界读取 + 批量写入，不假设同服务器 Linked Server 或分布式事务可用。
- 支持已有表，以及配置期按计划创建的目标表。
- 写入模式至少明确 insert / upsert；replace children / delete absent 必须单独配置及预览。
- SQL Server 内部可复用现有 BL；其它数据库类型按驱动能力报告 supported / unsupported，不能承诺所有方言自动兼容。
- 取得目标生成 ID 时必须使用源键关联，不能依赖批量插入返回顺序；同一源键重复时先报告冲突。
- 写外部数据库时若无法与本地映射状态同事务，使用目标业务唯一键 / 幂等键和提交后核对机制。
- 首批 PLM 数据库已确认为 SQL Server，且允许 API 与直接 Query 读取：优先以注册的 SQL Server 源连接发现产品 / Template / Tab 及修改，再按主路径调用 API 取 Tab 明细。具体版本、表、字段、连接和读取权限仍由元数据调查确定。允许查询不等于允许直接写 PLM 数据库；Query 导出平台能力必须交付，真实 PLM 目标的直写需明确其业务支持和写权限，不绕开业务规则。

### 9.4 转换规则

建议用有类型的转换链，支持：rename、cast、trim、日期格式 / 时区、decimal 精度与舍入、enum lookup、默认值、null 处理、字符串组合 / 拆分、数组映射、对象 flatten / nest、ID lookup。

每条规则包含输入类型、输出类型、空值策略、错误策略和规则版本。优先复用现有公式能力，但不能在普通字段规则中执行任意 C#、PowerShell 或未经作用域约束的 SQL。

预览同时显示源 JSON path / 列、目标字段、转换前后值、截断和精度损失。未知值、非法日期、溢出和枚举缺失应可定位到工作项和字段。

## 10. ID Mapping 与引用一致性

### 10.1 ID Mapping 的范围

必须覆盖业务记录、Entity 数据项、图片 / 文件，以及必要的多层子记录。配置元数据 ID（Template / Transaction / Field）与业务记录 ID 分开命名空间，不能共用一张没有类型区分的 `OldId → NewId` 字典。

建议逻辑字段：

```text
TenantScope / CompanyScope（按现有租户隔离方式实现）
SourceSystemInstanceKey / SourceObjectType / SourceObjectScope
SourceKeyCanonical / SourceKeyHash
TargetSystemInstanceKey / TargetObjectType / TargetObjectScope
TargetKeyCanonical / TargetKeyHash
Status / CreatedRunId / LastSeenRunId / CreatedAt / UpdatedAt
```

- 对象范围可包含 Template、Tab、Entity 类型、目标表或连接器定义的上下文。
- 键支持数字、字符串、GUID、复合键；保留类型、大小写及前导零语义。
- 用规范化类型化 JSON 或等价格式保存复合键；不能用简单字符串拼接制造碰撞。
- 长键用 hash 加速索引，查找仍校验规范化原文，不能仅依赖 hash 相等。
- 映射跨批次持续保存，RunId 仅作追踪；不能每次重跑重建一套互不相识的映射。
- 正向唯一性必须明确；反向可能多对一，发生歧义时不能任取一个旧 ID。
- 源系统实例不同，即使产品 ID 相同也必须隔离。

### 10.2 捕获和查找

- API 导入：目标提交后获取新 ID，并关联源 API 中的稳定键。
- Query 导入：目标生成 ID 通过源键关联写映射。
- 文件：真实文件服务返回的 AppFile ID 写映射；文件移动 / 内容写入失败不得只保存成功映射。
- 导出创建第三方记录：从第三方响应 / 状态查询取得远端 ID，与本地 ID 建立对应。
- 引用转换以批量 lookup 为主；大型映射不一次全载入内存。

### 10.3 缺失、冲突与循环引用

**缺失映射的字段级策略已由用户确认。** 每条引用字段映射配置 `missingPolicy`，适用于 Entity、文件、产品及主从记录的 ID lookup；不允许只在 Workflow 顶层设一个布尔值代替字段级规则。

| missingPolicy | 执行语义 | 必须明确的边界 |
|---|---|---|
| `fail` | 当前目标记录 / 保存聚合失败，记录缺失引用；不提交该失败范围的部分数据或成功映射 | 是否停止整个 Run 由独立的失败阈值 / Run 策略决定，不把一个字段失败默认扩大成全批中止 |
| `defer` | 暂缓目标记录，持久化缺失键及依赖，待映射可用后重新解析并保存 | 配置最大等待时间 / 解析轮数及最终失败处理；不能无限重试或标为成功 |
| `skip_record` | 跳过该字段所属的目标记录，记录原因和源键，不对其生成成功映射 | 明确目标层级是根记录、子记录还是保存聚合；子记录跳过不得被解释成整个产品跳过 |
| `set_null` | 将目标引用字段设为空后继续验证 / 保存 | 数据库列和 Transaction 业务规则均允许为空，且该字段已配置允许设空；不自动替换为 0、空字符串或旧 ID |

- 整包预览必须展示每个引用字段的 policy、命名空间、目标层级和暂缓终止条件；缺少必需策略时报配置错误或要求补齐，不能静默放过。
- 区分源字段原本为空与源值非空但查不到映射。原始 null 使用字段 null policy；有值但无映射才进入 missingPolicy。源键格式错误、映射查询失败或返回多个结果不能伪装成普通缺失并设空。
- `defer` 使用持久化 PendingReference / WorkItem 依赖记录，不占用数据库事务或长时间持有 Worker。新映射可用、依赖阶段完成或到达计划时机后进行有界重查；与 API 网络重试分别计数。
- 对于必填且不允许占位的字段，暂缓应延后整条记录 / 保存聚合；只有业务允许先保存主体时，才可先创建再补引用，不能写入非法占位 ID。
- 多个引用字段同时缺失时先收集并报告所有问题。执行器按目标保存聚合计算处理结果，已触发失败或跳过的范围不能因另一字段允许设空而继续写入；同一聚合内仍有必需暂缓依赖时不得提前提交为成功。
- `skip_record` 导致父记录缺失时，子记录按依赖关系处理，不创建悬空数据；目标服务只支持聚合原子保存时，在配置契约中明确可用的跳过粒度。
- 到达暂缓上限后，未解决项进入失败 / 未解决报告，Run 不得显示完全成功；不能自动改为 set_null 或保留旧 ID。用户补齐映射后可按范围重新处理。
- UI / 运行工具应按字段、对象类型和缺失源键查看暂缓 / 失败 / 跳过数量及影响范围；设空继续也需在结果中可追踪。
- 普通配置不支持把原系统 ID 直接作为本地外键兜底；确有保留 ID 的连接器必须通过明确的恒等映射及目标有效性检查表达。

按用户授权采用的默认冲突策略：冲突项报错并保留诊断，提供受控的关联已有对象或重建计划，不自动改写已使用的映射；不可执行的必填循环在预检阻止。记录级错误不自动扩大为整批中止，Run 失败边界按第 22.1 节执行。

有依赖时先拓扑排序。存在循环引用时采用两阶段：

1. 创建记录主体 / 占位记录，提交并捕获映射。
2. 通过 PendingReference 补齐关系。

目标必填约束不允许占位时，配置验证必须报出无法执行的循环，并要求指定业务可行的处理方式，不能临时关闭所有外键。

同一目标数据库内，业务记录和对应 ID Map 尽可能在同一事务内提交。跨系统和文件系统不存在通用原子事务，需用幂等、状态与对账保证可恢复性。

## 11. Entity、图片和文件

### 11.1 Entity

区分 Entity 定义与 Entity 数据。工作流引用下拉菜单数据时，通常需要导入数据项及父子 / 级联关系，而不仅是创建一个 Entity 元数据对象。

支持按源键导入，或按明确业务唯一键关联已有目标值。用户已确认按对象类型配置规则并自动复用，具体见第 11.3 节。大小写、语言、多级分类和重复显示名不能由 Agent 自行猜测。建立 Entity 数据项映射后，产品字段再引用本地 ID。

### 11.2 文件与图片

- 来源可为数据库二进制、受控路径、Provider API 下载等，由连接器声明支持范围。
- 按现有 AppFile / 图片服务写入元数据、原文件、缩略图等必要内容；不能直接沿用 PLM 的服务器路径。
- 支持重试和临时下载、长度 / hash 校验、大文件流式处理、内容去重策略及错误记录。
- 外部签名 URL 可能过期，应在运行期解析 / 刷新，不把临时 URL 当作永久引用。
- 区分相同源文件重复出现与不同源文件内容相同；可按已配置源键 / 内容 hash 等规则自动复用，但必须区分仅复用二进制内容与复用 AppFile 业务记录，规则见第 11.3 节。
- AppFile 主键按现有服务生成，不默认依赖 `IDENTITY_INSERT` 或强行保留第三方 ID。

现有 `APP.AgentPlugins.PlmImport/EntityImportTools.cs`、`ImageImportTools.cs` 和 `Migration/PlmImportEngine.SketchImport.cs` 可作为适配参考。现有专用迁移可能采用保留 ID 等策略，不能未经审计就推广到通用同步。

### 11.3 按对象类型自动匹配和复用（用户已确认）

Entity 数据项和文件分别配置 `matchRules`、对象类型 / 范围和 `onNoMatch` 等策略，可按子类型进一步细分。配置包预览规则和样本命中情况，运行时在批准范围内自动处理，不逐个匹配要求人工确认。

| 对象 | 规则示例 | 必须限定的范围 |
|---|---|---|
| Entity 数据项 | 源键 / 现有 ID Map，或明确业务代码及复合业务键 | 租户 / 公司、Entity 类型、必要父级 / 分类及语言等业务维度 |
| 文件 / 图片 | 源系统文件键，或完整内容 hash + 长度及必要兼容条件 | 租户 / 公司、权限和文件用途 / 类型；不能仅凭文件名、临时 URL 或路径判同 |

- 优先查已有有效 ID Map，再按已配置的匹配规则查目标候选；已有映射与业务匹配指向不同目标时报告冲突，不自动改绑。配置必须明确规则优先级，不可自动退化为名称模糊匹配。
- 精确匹配一个候选且目标可复用时关联该目标；无候选时按 `onNoMatch` 新建或报错；出现多个候选必须报错并列出有界、脱敏的候选信息，不能任选第一条。
- 多条规则分别命中不同目标同样属于歧义；大小写、空格、编码、文件 hash 算法及复合键规范化必须在规则中确定，不能由 LLM 按每条数据临时猜测。
- 复用成功后把该源对象键映射到真实已有目标 ID，记录匹配规则版本、依据及 created / reused 来源；后续产品引用直接使用此映射，不重复创建目标对象。
- 多个源键可能复用同一目标，允许的多对一关系必须显式记录。导出反查出现多个旧键时依靠目标系统实例和对象范围消歧，仍不唯一则报错，不把自动复用误当作反向唯一。
- 自动复用不自动授予覆盖已有目标字段 / 文件内容的权限。共享对象更新应有独立字段 / 内容策略；未配置时保留现有内容，只建立关联，不能因某次导入覆盖其它产品正在使用的共享资源。
- Entity 业务代码的唯一性在相应父级 / Entity 范围内判断，显示名称相同不能证明是同一业务对象。
- 文件按内容匹配时完成真实内容 hash 和长度验证，不信任未验证的源 hash 声明；若原文件相同但权限、业务元数据或使用规则不允许共享 AppFile ID，可仅复用底层内容并创建独立业务元数据，前提是现有文件服务支持。
- 目标文件记录指向缺失 / 损坏内容，或目标已停用 / 删除时，不作为有效复用命中；按显式修复 / 新建 / 错误策略处理，不写假成功映射。
- 并行导入的匹配后创建存在竞态，需使用业务唯一约束、受控锁或等价机制保证原子关联 / 创建；冲突后重新查询并验证，不能简单重复插入或吞掉唯一键异常。
- 复用已有或共享对象后，源端删除不自动删除该目标。结合引用检查、资源归属和其它源映射判断：保留共享实体，更新当前源关联状态；禁止级联删除其它来源仍使用的数据。
- 工具预览和对账区分 created / reused / conflict / missing-content 等计数，并可追踪每条关联的依据。历史映射的批量合并 / 改绑不由自动复用隐式执行。

## 12. 大规模运行、幂等与恢复

### 12.1 Product–Template–Tab 工作项

建议把业务上的多层遍历展开成持久化工作项，而不是把所有产品加载进一个 FormData。每项至少包括：

```text
RunId / WorkItemId / WorkItemKey / Phase / RouteKey
SourceProductId / SourceTemplateId / SourceTabId / Variant
PipelineRevision / Status / AttemptCount / NextAttemptAt
LeaseOwner / LeaseExpiresAt / HeartbeatAt
SourceVersion / ResponseRef / ResultRef / LastError
```

- 唯一键至少覆盖 Run、阶段、对象范围和变体，避免源查询重复行导致重复请求。
- 一个产品可能有多个相同模板实例，需包含真实实例键，不能只靠 TemplateId。
- 路由由 Template + Tab + 必要版本 / 种类条件解析；检查全量覆盖和多重匹配。
- 产品主记录可独立作为第一阶段工作项，避免每个 Tab 重复创建产品。
- 外部 API 次数约为实际工作项数 × 分页数 × 尝试次数；不得按“上万产品”直接承诺固定完成时间。

### 12.2 Worker 与状态机

建议实现数据库持久化队列加可恢复 Worker。仓库有 `BackgroundService` 示例，但本次没有确认已有可直接复用的通用持久化 Workflow 队列；实施者需要先调查，再决定扩展现有运行器或新增专用 Worker。

Run 状态建议：`Planned → Queued → Running → Succeeded / CompletedWithErrors / Failed / Cancelled`，另有 `CancelRequested`。有条件需要人工核对时可进入 `NeedsAttention`。

WorkItem 状态建议：`Pending / Leased / Running / RetryWaiting / Deferred / Succeeded / Skipped / Failed / UnknownOutcome / Cancelled`。

- 原子领取任务、短租约、心跳续期、过期接管；同一工作项不得被两个 Worker 同时有效提交。
- 提交时校验租约 token / attempt token，防止过期 Worker 迟到覆盖新结果。
- Worker 显式恢复租户执行身份，不依赖原 HTTP 请求线程的 CurrentIdentity。
- 定义配置快照：运行开始后编辑 Workflow 不改变在途 Run。
- 恢复默认继续同一快照。使用新配置重试应创建明确关联的新 Run / retry generation。
- 不用单个 `Task.Run` 加内存 Session 作为可靠长任务存储。

### 12.3 重试、限流与分页

- 按 Provider / 外部系统限流，并限制全局并发；不能只为每个 Workflow 单独限流而突破同一 PLM 配额。
- 对 429、暂时网络错误和指定 5xx 使用退避、抖动、最大次数及 Retry-After；具体重试状态可配置。
- 认证失败、Schema 变化、非法映射等配置错误默认停止对应路由 / 批次，避免大量无意义重试。
- 记录分页游标或保存原始响应，明确恢复粒度；页级成功不代表整个 Tab 已完成。
- Query 清单优先 keyset / 稳定排序；源清单变化时使用快照或版本 / 上界条件，不仅依赖易漂移的 offset。

### 12.4 写入幂等与远端未知结果

- 本地 upsert 按真实源业务键 / ID Map，重复运行更新或跳过，不重复插入。
- 子表同步按第 9.0.1 节配置 append / upsert / replace_within_parent，分别维护层级匹配键、影响范围和技术重试幂等性。
- 数据和本地映射提交成功但工作项状态未写入时，恢复应根据唯一键 / 结果记录识别已完成写入。
- 远端 POST 超时可能已成功。标记 `UnknownOutcome`，优先使用稳定幂等键或业务键查询确认；没有确认机制时停止自动重发并进入人工处理。
- 对外部系统不能承诺通用 exactly-once。目标是 at-least-once 调度配合业务幂等和未知结果核对。

**首批 PLM 的适配要求（7C 已确认）：** 上述 at-least-once 指可重领的任务调度，不代表远端非幂等写入可以重复发送。必须持久化区分尚未发送、发送中、成功、明确失败及结果未知；进程在发送前后崩溃而无法证明是否送达时，恢复到结果未知，不直接回到待发送。相同本地导出操作的重复点击 / 领取由账本和唯一约束合并；新业务变更仍产生独立操作。结果未知只能经已验证的只读核对或人工证据解决，不能靠清空状态、全量重跑或“最多三次重试”重新发出。解决过程记录操作者、证据、远端 ID 和处理结论，只有证实成功才能写成功 ID Map，只有证实未应用才能允许重新发送。无可用证据则保留未解决状态。
- 取消不是回滚；不要自动删除已导入产品、Entity 或远端已创建记录。

### 12.5 事务边界

建议默认以一个工作项或一个目标主从聚合为本地事务边界。源 API 请求和长文件下载不占用长数据库事务。跨 Tab、跨数据库和跨系统的补偿需要显式配置；不能承诺“整个 PLM 迁移一个事务”。

### 12.6 手动、定时和外部触发（用户已确认）

三种方式共用 `WorkflowRunStartService`（建议名）的参数校验、权限检查、版本固定、幂等受理及入队逻辑，最终进入同一持久化 Worker。不得为 Scheduler 或 Webhook 再写一套产品迁移循环。

| 启动方式 | 入口和运行授权 | 启动结果 |
|---|---|---|
| 手动 | Workflow 页面、Agent 或受权操作界面；预览指定范围，单独确认启动 | RunId、配置快照、参数及范围摘要 |
| 定时 | 已启用且取得独立运行预授权的 Trigger；Scheduler 以限定身份启动 | 调度实例标识、RunId 或排队 / 跳过原因 |
| 外部 API / Webhook | 已启用且取得独立运行预授权的 Trigger；认证调用方 / 验证事件，参数只能落在批准范围 | 持久化接收后返回 RunId 或 ReceiptId；长任务不在请求内完成 |

**运行授权与身份：**

- 配置包中可以包含 Trigger 定义，但确认配置包不会自动启用其业务运行能力。后续单独的运行授权可针对一次手动运行，或针对特定 Trigger 的持续自动执行范围。
- 自动触发的预授权明确 Workflow / 配置版本、数据范围、可变参数白名单、删除策略、运行身份和有效 / 撤销条件；批准后每次合法触发不再等待 ask_user。
- 实际触发时仍验证身份和权限是否有效。被撤销 / 禁用的用户或服务身份不能继续启动；事件不能指定任意租户、数据源、SQL、目标表、API 或替代运行身份。
- 默认建议绑定明确批准的配置版本；若允许自动使用新版本，必须在版本发布时验证和更新运行授权，不能把旧范围的授权静默扩展到新写入 / 删除范围。最终 UI 形式在开发细化时明确。
- 如用户只批准配置、尚未批准自动运行，Trigger 可以保存但应显示“待运行授权”，不能为配置测试发出真实业务写入。

**定时调度：**

- 优先调查并复用现有 Windows Scheduler 配置与启动入口；可扩展为统一 Trigger 适配器，但不能让两套调度器同时触发同一计划。
- 配置执行时间 / 频率及显式时区，存储和比较到期实例使用明确 UTC 时间。支持预览未来触发时刻，夏令时的重复 / 缺失时刻规则需明确，不能依赖服务器本地时区。
- 声明服务停机错过计划时的处理方式：跳过、补一次或有上限地补跑；避免重启后无界补发。
- 调度实例以 Trigger + 计划到期时刻等稳定键去重，多实例服务不能为同一到期计划重复创建 Run。

**API / Webhook：**

- API 模式使用项目现有认证 / 授权机制；Webhook 按连接器能力验证签名或受控认证、时间戳和重放条件，密钥由服务端保存及轮换，不交给 LLM。
- 建议版本化事件封套包含 eventId、eventType、occurredAt、sourceSystemKey、payload；字段映射可配置，第三方不符合该封套时由适配器规范化。
- 验证事件类型、Schema、来源系统、允许产品范围及参数映射。事件中的产品 ID 只作为经过校验的参数，不直接作为 SQL、表名或任意表达式执行。
- 先持久化接收记录和受理状态，再返回成功接收；采用事务或 outbox 等可靠交接，防止返回已接收后丢失任务。重复事件 / API Idempotency-Key 返回原受理结果，不创建重复 Run。
- eventId 的去重范围包括 Trigger 和来源；API 模式定义稳定 Idempotency-Key 契约。缺少可用事件键时按连接器契约拒绝或生成有明确窗口的去重策略，不宣称可以无条件识别所有重复事件。
- 返回已接收不等于迁移成功；提供受权的 Receipt / Run 状态查询。受理失败可由调用方重试，已受理后的业务失败走运行重试机制，避免第三方投递重试与 Worker 重试相乘造成重复写入。
- 单个事件可生成一个 Run，或通过明确的聚合窗口生成有界批次；粒度是 Trigger 配置。聚合不得丢失原 eventId 到工作项的追踪。

**重叠运行与可观察性：**

- Trigger 配置 `queue / skip / parallel` 等重叠策略，并明确 Workflow、目标对象或源产品范围的互斥边界；默认串行排队、每个 Workflow 同时运行 1 个 Run。队列必须有界，满载明确拒绝受理或记录失败，不静默丢弃；调高并发前按第 22 节验证配额和容量。
- 并发策略与 Provider 限流、产品写入锁及 Run 幂等共同生效；多入口同时启动同一产品不能绕过冲突保护。
- 停用 Trigger 不自动取消正在执行的 Run；取消是独立操作。日志关联 Trigger、调度实例 / Receipt、调用方、授权及 Run。
- 监控展示最近 / 下次触发、失败受理、重复投递、排队 / 跳过、授权失效与对应 Run；不得只在 Agent 聊天内可见。

### 12.7 全量与增量处理（用户已确认）

Workflow 配置 `syncMode=full / incremental`，所有手动、定时、API / Webhook 启动统一解析该配置并固定在 Run 快照中。是否允许单次运行覆盖默认模式须作为显式选项并纳入运行授权；不能由 Trigger 参数绕过配置或任意修改进度。

| 模式 | 选择范围与结果 | 约束 |
|---|---|---|
| `full` | 处理当前声明范围内的完整源清单，按既定写入策略可重复运行 | 全量不代表清空目标表；本地移除仍由第 9.0.2 节及范围内替换策略控制 |
| `incremental` | 只发现已提交增量边界之后的新增 / 修改，必要时接收明确删除事件；生成通常相同粒度的工作项 | 必须有可靠变更依据及初始化方案，不能用本次任务启动时间猜测上次成功进度 |

**增量能力与配置：**

- 每个源 / Pipeline 声明 `incrementalStrategy`，可选可靠修改时间 + 稳定键、递增版本 / 变更序号、Provider delta token 或可靠事件流。不同数据源可使用不同策略，由 Workflow 汇总编排。
- Query 导入在源库读取变更；API 导入由源查询 / API 元数据发现变化后取相应 Tab；导出从 APP 的可靠变更数据选择记录。不假设所有本地写入路径都会更新同一个 ModifiedAt 字段。
- 验证变化覆盖范围：主产品、子表 / Tab、引用数据、文件及所需删除事件；不能只看产品主表时间而遗漏独立发生的 Tab 或文件修改。仅能检测产品变化时，应明确按变化产品重取相关 Tab，不能声称具有 Tab 级精确增量。
- 如 API 不提供过滤能力，可通过可靠的源变更查询发现产品 / Tab，再调用 API 取当前数据；没有任何可靠变更来源时，配置增量应报出具体不支持原因，不静默改成全量扫描后宣称已支持可靠增量。
- 初始化策略显式选择：成功全量后建立一致基线、从指定合法边界回溯，或连接器提供的完整初始 delta。不能在首次无 checkpoint 时默认从“现在”开始并遗漏已有数据。

**首批 PLM 已选择可靠更新时间策略（6B）：** 从 SQL Server 查询发现变化，按真实更新时间字段和稳定唯一键进行键集分页；API 可继续按产品 / Tab 拉取当前内容，不要求其另有增量接口。确认各表更新时间的类型、精度、时区、更新机制及 Tab / 子表 / 文件的覆盖范围，区分 SQL Server 的 `timestamp / rowversion` 与日期时间类型，不能将前者当日期解析。时间窗、重叠及迟提交处理按下述规则实现；可靠更新时间不是已经存在删除事件的证据。

**窗口、顺序与进度：**

- 每次 Run 固定下界、可用的源高水位 / 上界及参数范围，说明边界的包含 / 排除规则。时间型来源考虑精度、时区、源时钟及事务迟提交，采用可配置重叠窗口并以业务键 / 源版本去重。
- 同一时间戳的多条记录用稳定唯一键作次序键；分页 / 恢复不能只保存一条时间戳就跳过同时间其它记录。Provider 不透明 token 则按其契约使用，不自行解释为时间。
- checkpoint 命名空间至少包括租户、Workflow、来源系统实例、增量流 / Pipeline 和同步范围的兼容性标识。权限、筛选或映射语义变化后需验证兼容，不能盲目复用旧进度或为每个无关配置版本重新从零开始。
- checkpoint 是“已安全处理的源进度”，与单个 Run 的分页 cursor、已接收事件位置及 WorkItem 状态分开存储。收到响应、读完一页或任务入队不等于已完成业务写入。
- 建议基础实现仅在本窗口相关工作项和必需引用全部成功、或按明确策略终结时推进已提交边界；失败、Deferred 或 UnknownOutcome 阻止默认推进。恢复继续原窗口，利用幂等跳过已完成项。
- 如需在部分失败时继续推进扫描进度，必须另外持久化失败键 / 源版本及可靠重放依据，区分扫描位置和已提交业务进度，并先通过故障恢复验收；不得直接取已看到的最大时间覆盖 checkpoint。
- 显式 `skip_record` 可以作为配置允许的终结状态，但保留被跳过键和原因供后续补跑；`set_null` 按实际保存结果记录。不得把尚未解决的暂缓项当成已跳过以推进边界。
- 同一增量流并发 Run 必须串行推进或使用版本校验；后完成的旧窗口不能回退 / 覆盖新进度。重复事件和迟到事件继续受工作项幂等约束。
- 增量时没有出现某个源对象不构成删除证据；只处理明确可靠的删除事件，或另行运行完整范围的删除对账。

**重置、重跑与报告：**

- 同一 Run 的恢复不重置 checkpoint；针对失败 / 跳过源键补跑也不擅自推进其它流的进度。
- checkpoint 重置 / 回退及重新基线是显式维护操作，需要展示受影响范围并取得单独授权；不复用普通 Pipeline 更新悄悄清零进度。实现对应管理工具时遵循同样的 plan / revision 规则。
- 全量重跑是否重建增量基线必须显式指定，只有完整一致枚举和处理成功后才提交，不能用全量开始 / 结束的本地时间直接替代源高水位。
- 对账报告包含模式、上下界 / token 摘要、变更来源、候选数、重叠去重数、失败及未解决项、checkpoint 推进状态；不把进度被阻塞的批次标为完全成功。

## 13. PLM 场景的完整配置方案

### 13.1 导入主流程

1. 检查租户数据源、Provider、API、目标应用和权限。
2. 发现 Template / Tab 结构，准备模型和字段 ID 目录。
3. 配置 Entity、图片和文件 Pipeline，完成前置导入和映射。
4. Query 获取产品、模板实例、Tab 和必要版本信息，保存 Product–Template–Tab 清单。
5. 验证路由覆盖，按依赖生成产品主体和 Tab 工作项。
6. 每项绑定当前产品 / 模板 / Tab 参数，实时请求 API，处理分页。
7. 解析和转换结构、批量查引用映射、写入目标记录并捕获新 ID。
8. 第二轮补齐可延迟引用。
9. 对账并输出批次摘要、失败项和可重试项。

### 13.2 导出主流程

此流程作为独立导出 Workflow 保存和运行，不与导入 Workflow 自动配对协调。

1. 选择本地 Transaction / 产品范围和导出方向。
2. 验证目标所需 Entity / 文件是否已存在；必要时先导出资源并记录映射。
3. 按本地产品 / Tab 生成工作项。
4. 根据路由选择 API、Data Transfer 和操作类型。
5. 转换引用 ID 和 Payload，推送，校验响应业务状态。
6. 保存远端 ID、版本和成功状态；未知结果执行核对。
7. 对账本地选定数据、实际发送范围和远端确认结果。

Query 路径共享工作项、转换、引用和对账机制，仅替换 transport，不复制一套完全不同的状态机。

## 14. 校验、预览、授权与可观察性

### 14.1 配置校验必须覆盖

- Workflow 根命令存在、树无环、子步骤无悬空引用、排序一致。
- API Operation、Data Transfer、目标 Transaction、字段和 Import Setting 均存在且归属合法。
- path / query / body 变量类型和作用域一致；路由输出不是不受控任意表达式。
- 映射具有有效 JSON path / 列、目标类型兼容、必填字段有来源。
- 全量 Template / Tab 路由覆盖，无歧义；源版本变化能报错。
- 引用依赖和循环有可执行方案；缺失映射策略明确。
- 目标唯一键、写入策略、主键返回策略明确。
- 远端创建具备与实际能力匹配的可靠性方案：幂等、已验证的结果核对，或首批 PLM 的持久化账本 + 未知结果隔离 + 人工证据解决；方案不得宣称未具备的自动重发 / 核对保证。
- 更新 / 删除数据的条件范围可预览；禁止不带范围的意外覆盖。

### 14.2 确认粒度（用户已确认：整包一次，运行另行确认）

完整 Workflow 的配置过程固定为：

```text
发现已有配置与需求
  → 生成整包计划（Provider/API、模型、映射、Pipeline、路由、Workflow/Command）
  → 展示配置差异、作用范围及执行依赖
  → 用户确认一次，并在服务端关联 planRef + planHash + 身份与对象范围
  → 按依赖顺序应用整包，不对子配置重复弹出确认
  → 回读关键配置、执行整体验证并报告结果
  → 按需生成运行计划，另行确认运行范围后启动
```

整包计划必须满足：

- 覆盖会创建、更新或删除的全部配置对象、影响及预期版本。模型变更先生成计划，用户不需要先批准建模、再批准 API、再批准 Workflow。
- 新建对象尚无真实 ID 时使用 stable key / 临时键表达依赖，应用阶段把模型、Field、Transfer 和 Command 的返回 ID 正确解析到后续子操作；纯 ID 解析不构成新增确认。
- 计划内容不可变；保存其版本 / 哈希、目标范围和相关配置基准版本。用户确认事件由共享平台桥接到服务端计划，不能只相信模型传来的 confirmed=true 或口头“用户已确认”。
- 现有 API / Form 配置工具的单操作确认行为可以保留供其它 Agent 使用；本 Agent 的整包应用通过共享业务服务或可验证的包授权上下文执行，不复制写入逻辑，也不全局取消现有工具的确认规则。
- 包授权只适用于已批准操作及有效身份 / 权限，不能用来调用包外写工具。计划元数据和日志仅保存密钥引用 / 版本，不泄露密钥明文。
- 应用前重新验证权限、配置版本和依赖；计划过期或其它用户修改对象后返回冲突并重建预览。新增对象、扩大范围、改变映射 / 删除含义等包内容变化须重新确认，不能静默扩大原批准范围。
- 跨对象 DDL / 配置更新未必能同事务提交。保留每步状态、操作幂等键和返回 ID；部分失败清楚报告已完成与未完成内容，不声称整包成功，不默认删除已创建对象回滚。
- 同一未变更计划在授权仍有效、权限及依赖校验通过时可幂等续作，不因内部子操作数量增加而重复弹确认。若续作需要改变计划、处理外部冲突或重新取得有效授权，则先重建对应计划和预览。
- 操作授权的有效期、撤销和恢复实现沿用平台能力并在开发时细化；产品结果必须保持“一次批准完整配置范围，包内不逐项确认”。

运行启动与配置保存分开。一个配置包被批准不自动意味着允许立即全量推送 PLM；手动运行计划需说明配置快照、数据范围和写入 / 删除影响，用户另行确认后启动。定时和外部触发使用第 12.6 节的独立预授权，批准范围内自动执行，不等待聊天确认。实际运行按已确认规则批量处理，不逐条弹确认。

失败的确认回调、超时或用户未回答不得变成批准；`confirmed=true` 不能替代权限验证或用户确认事件。

### 14.3 日志和监控

Run、WorkItem、Attempt、API 请求、目标记录和 ID Map 具有关联标识。日志记录错误码、路径、耗时、重试原因和计数，密钥与敏感字段脱敏。

Monitor 应支持按产品 / Template / Tab / 错误筛选，查看失败样本和配置版本，选择范围重试、取消和下载对账结果。聊天只展示摘要和链接，避免海量工具结果。

Run 结束时统计 selected / succeeded / skipped / failed / deferred / unknownOutcome，不把失败或延迟引用隐去后报告全量成功。

## 15. 建议代码改动范围

以下新文件名可按项目命名习惯调整，但职责应保留。

| 层 | 建议改动 |
|---|---|
| Agent 常量 | `APP.BL/AIAgent/GenericAgent/WorkflowConfigConstants.cs`：SkillKey、LibraryKey、HostContext key；不放运行时固定 Prompt |
| Agent 插件 | `Plugins/WorkflowConfigPlugin.cs`、`IntegrationConfigPlugin.cs`、`WorkflowRuntimePlugin.cs`：薄包装、参数和上下文解析 |
| 配置服务 | 新建共享 Workflow 配置 / 校验 / 适配服务，调用现有 `AppTransactionCommandBL`、Form 配置和 API 配置 BL |
| 集成服务 | Pipeline、Mapping、IdentityMap、Route、Resource adapter 等确定性服务 |
| 运行服务 | 统一 RunStart 服务、Run / WorkItem / Attempt 仓储、租约、Worker、Provider 限流和恢复；与现有 BatchLog 适配 |
| 触发服务 | Scheduler 适配、API / Webhook 接收、Receipt / 去重、预授权和参数绑定；共用 RunStart 服务 |
| DTO | 在现有 DTO 项目新增版本化配置、预览、错误、运行状态契约；避免把全套运行字段塞入聊天 DTO |
| 现有 BL | 核实并修复 SQL 字段契约、实时 API 导入路径、参数绑定、POST 查询响应等共享问题 |
| Web | 优先现有 SharedAgentController；运行 / 监控如需新端点只转发 BL，不含 LLM 或产品逻辑 |
| React | Workflow 编辑器共享 Agent Dock、HostContext / Reload、运行详情与失败项视图 |
| 迁移 | Agent / Library / Tool 注册和订阅；必要扩展表 / 索引；幂等部署和管理员自定义保护 |
| 旧代码 | 新入口停用旧 Controller / Panel 调用；删除前检查所有引用和兼容需求 |

新建工具、Agent 和数据库迁移时同时更新最终注册清单、参数 JSON Schema、可见性和权限说明。不要仅新增 C# Attribute 而遗漏 Agent Management 可见的工具注册。

## 16. 分阶段开发计划

以下 Phase 是内部实现与验证顺序。首个正式可交付版本必须累计通过四条数据路径和第 21 节的 Workflow 全模块能力验收，以及本文件中其它已确认要求；阶段性演示、单路径原型不等于正式首版交付。

### Phase 0：契约审计和实施细化

- 逐项复现第 4.4 节问题，检查相关调用方和真实租户元数据。
- 调查现有 Workflow 保存、创建、批次启动和监控接口，确定复用点。
- 确定源 / 目标数据库类型、PLM API 认证、分页和写入成功格式。
- 输出最终 DTO、存储迁移、工具注册和 ActionType 适配方案；待定项写入第 19 节。
- 按第 21 节完成全模块控件清单、字段 / BL / 工具覆盖矩阵和知识包索引，处理外部 Task 上下文、Scheduler 部署及运行标识差异。

**完成条件：** 每个承诺的步骤 kind 有实际执行路径；不存在仅通过 Prompt 宣称支持的动作。

### Phase 1：受管理的 Workflow 配置基础

- 注册新 Agent、工具库和工具；Agent Management 可编辑和 Test Run。
- 支持创建 / 读取 Workflow、完整树、组合、条件、真实顺序、Command 和 Transfer 绑定。
- 实现配置包计划、一次确认、依赖解析应用和状态回读；API / 模型 / 映射 / Workflow 的子操作不得重复要求确认。
- 修正新工具使用的 SQL 和 API 执行契约；加入版本验证。
- 接入 Workflow 编辑器共享聊天入口并支持 Reload。
- 开启独立 Agent 聊天入口，完成 Workflow 选择 / 创建及编辑器导航；两入口验证同一受管理 Agent 配置实时生效。
- 实现第 21 节的 Parameter、Task 引用 / 条件 / Batch、全 Operation 类型配置、知识加载校验、Save As 和菜单发布；完成运行窗口 / Monitor / 日志的 Host 导航协议。

**完成条件：** 从 Agent Management 创建的简单 SQL + API Workflow 能在现有编辑器正确展示并执行，保存后回读一致；新入口不调用旧硬编码 Agent。

### Phase 2：四种数据路径和引用闭环

- API 导入、API 导出、Query 导入、Query 导出。
- Schema → 模型计划和应用，字段转换与路由。
- 验证依赖配置为空时的完整配置能力：除已注册的数据源和必要认证引用外，由同一个 Workflow Agent 创建所需 API、模型、映射、Transfer、Command 和 Workflow，不要求先使用其它 Agent。
- 通用 ID Map、一个 Entity 引用和一个真实文件引用。
- 主从数据、响应 ID 捕获和转换预览。

**完成条件：** 一个产品、一个 Template、一个 Tab 的四路径样例可重复执行，映射和真实引用正确；重跑不重复建表 / 建模型 / 插入业务对象。

### Phase 3：规模化与恢复

- 清单分页、持久化 WorkItem、租约、限流、重试和配置快照。
- 延迟引用、未知远端结果处理、运行 Monitor 和对账。
- 使用真实复杂度的多 Template / Tab 数据做容量验证。
- 用户已确认 APP / PLM 各有独立测试环境，使用已授权的两端测试连接验证；现有调用代码 / 样例先转为可执行契约夹具，再作测试环境比对。首次全量完成时限先经压测确定，不预设 8 / 24 小时 SLA。

**完成条件：** 运行过程中关闭页面、结束 Agent 会话、重启服务均能按设计继续或恢复；失败项可单独处理；没有重复推送或静默遗漏。

### Phase 4：增量、调度和迁移收尾

- 手动、定时和 API / Webhook 三种启动方式均属已确认范围；手动闭环可先完成内部验证，自动触发在此阶段完成，不能作为未承诺的可选功能省略。
- 每个 Workflow 可选 full / incremental 属于已确认范围；实现可靠变更发现、初始化、固定窗口、checkpoint 安全提交、失败补跑及进度管理。删除同步按第 9.0.2 节实现。
- 调度复用现有 Windows Scheduler 等适配，三种方式共用启动服务；完成预授权、时区 / 补跑、事件去重、可靠受理和重叠运行策略。
- 迁移历史配置，退役旧聊天入口，补齐操作文档。

**完成条件：** 全量 / 增量 / 调度语义明确，有升级兼容和可追踪结果。不能因这些属于后续阶段就将总体需求标记为已全部完成。

## 17. 验收与测试矩阵

这里要求的是集成和故障场景验证，不为纯 UI 文案或镜像实现增加无意义测试。使用隔离测试数据库、模拟 API 及经授权的 PLM 测试环境；不在生产库做破坏性验证。

| 类别 | 必须验证 |
|---|---|
| Agent 管理 | Agent Management 可见 / 可编辑；修改 Prompt、订阅、排除项后运行生效；重复部署不覆盖管理员设置 |
| 完整链路配置 | 在仅具备数据源 / 认证引用及源结构资料的隔离环境，单一 Workflow Agent 可生成整包并应用全部依赖；API 和 Query 均能创建目标结构；依赖已有时正确复用；无需 agent_call 或人工补配绑定 |
| 入口一致 | 独立聊天和编辑器同 SkillKey、同工具及受管理配置；独立入口能选择 / 创建 Workflow；双入口修改和回读一致；会话切换不串对象；HostContext 冲突拒绝；跨租户 / 公司隔离 |
| Workflow 契约 | SQL 实际执行；API 绑定存在；未知动作拒绝；嵌套组合回读完整；重排改变真实顺序 |
| API 导入 | GET、POST 查询、path/query/body、分页、空 Tab、错误 JSON、Schema 漂移、主从数组 |
| API 导出 | Payload 正确、引用 ID 正确、返回远端 ID、200 业务失败、异步任务状态 |
| Query 两方向 | 已有目标 / 新目标、不同连接、类型转换、生成 ID 关联、重复源键、有限批次写入 |
| 落库方式 | API / Query 导入分别验证 table / transaction；同一 Workflow 可混用；Transaction 公式和业务校验实际生效；保存失败无成功映射；不支持的后台操作在预检时报错 |
| ID Map | 同 ID 不同对象 / 系统不冲突；复合键和前导零；跨 Run 复用；缺失策略；反向歧义 |
| 字段级缺失引用 | 同一 Pipeline 不同字段可分别 fail / defer / skip_record / set_null；原始 null 与 lookup 缺失区分；不可空字段拒绝设空；暂缓可恢复且有终止条件；跳过层级准确；歧义 / 查询错误不被当成缺失设空 |
| Entity / 文件 | Entity 数据项和级联关系；下载真实内容；AppFile 引用可访问；失败不留假成功映射 |
| 自动匹配复用 | 按对象规则和父级 / 权限范围精确复用；重复候选 / 规则互相冲突报错；已有映射不被静默改绑；并发不重复新建；共享内容不被意外覆盖或删除；多源复用的反查歧义可定位 |
| 幂等 | 同一配置二次应用不重复创建；业务二次执行不重复写；子表重跑符合 append/upsert/replace 规则 |
| 全量 / 增量 | 各 Workflow 可分别选择模式；初始化无遗漏；相同时间戳多记录、迟提交 / 重叠窗口、独立 Tab 修改、失败后恢复均正确；失败 / 暂缓 / 未知结果不误推进 checkpoint；并发窗口不覆盖进度；不支持增量的来源明确拒绝 |
| 重复导入策略 | 各 Pipeline 和主从层级策略独立；匹配键及可更新字段生效；跳过父表时子表按配置处理；追加技术重试不重复；分页失败不触发替换；替换不误删其它父记录，引用与 ID Map 保持一致 |
| 源端删除 | 各 Pipeline 独立 keep / deactivate / delete，默认 keep；失败 / 不完整清单和筛选变更不误删；只处理归属范围；引用阻塞正确；软删、业务删除服务、映射 tombstone 和重新出现策略生效 |
| 引用依赖 | 父子先后、跨产品依赖、循环引用第二阶段、不可延迟的必填循环报错 |
| 故障恢复 | 写入后状态提交前崩溃；Worker 租约过期；旧 Worker 迟到；中途重启；过期游标 |
| 远端未知 | 第三方已成功但响应丢失；没有幂等支持时不盲目重发；核对后正确归类 |
| 首批 PLM 7C | 关闭幂等键与 API 业务键查重的模拟器；发送后超时 / 崩溃、重复点击、Worker 接管和整批恢复均不重复发送未知操作；只读核对或人工证据可关闭未知项；未证明成功不生成成功映射 |
| 首批 PLM 6B | SQL Server 更新时间 + 唯一键的同时间戳跨页、窗口重叠、迟提交、独立 Tab 更新、服务重启及 checkpoint 验证；已硬删除记录不会因时间增量缺席而被推断为删除 |
| 性能 | 上万产品及实际 Tab 数；内存有界；限流生效；Worker 并发不重复领取；实测吞吐报告 |
| 运行隔离 | 在途 Run 不受后续编辑影响；取消不撤销已完成写入；恢复使用原快照 |
| 方向边界 | 导入 / 导出分别配置和启动，互不自动创建 / 触发对方；反向 ID 查找可用；删除只按当前方向传播；没有隐含双边冲突合并；同一目标的并发约束仍生效 |
| 三种启动 | 手动 / 定时 / API / Webhook 进入相同启动服务；无浏览器 / 无 Agent 会话可自动运行；无运行预授权时不启动；撤销和版本 / 参数范围验证有效 |
| 调度与事件 | 时区和夏令时、停机补跑、多调度实例去重、Webhook 签名 / 重放和幂等键；接收后崩溃不丢任务；重复投递不重复 Run；重叠策略跨入口生效 |
| 预览与授权 | dryRun 无配置 / 业务 / 远端写入；取样为显式操作；完整包只确认一次且子操作不弹确认；配置应用不自动运行；运行另行确认；过期预览 / 范围扩大拒绝 |
| 配置包应用 | 临时键正确解析为真实 ID；外部版本冲突可定位；部分失败报告真实状态；未变化且授权有效的计划可幂等续作；包授权不能用于包外操作 |
| 对账 | 所有状态计数可核对；缺失映射、悬空引用、文件失败均可定位；不得错误报告全量成功 |

每阶段交付应附实际验证命令 / 测试结果及未完成项。没有真实 PLM 环境时，明确哪些结果仅来自模拟器，不把模拟通过写成生产已验证。

## 18. 建议的初始 Agent 指令内容

本节供种子和 Agent Management 初始 Prompt 使用。实际 Prompt 存入受管理配置，不在 BL 新增硬编码执行分支。

```text
你是 App Workflow Agent，帮助用户配置和检查 AppAI Workflow Automation。
你负责 Workflow 全模块，必须会解释和配置 Parameter、当前及外部 Transaction Task、组合/条件/Batch、所有受支持 Operation、Scheduler、菜单发布，以及运行、监控和日志；数据集成只是重点场景。
先按当前能力目录加载适用的 Workflow 和 Operation 知识章节；区分前端可选、后端支持、遗留只读及尚待实现的能力，不从名称猜测语义。
区分 Command 定义与树上的引用边、当前表单与外部 Transaction 新建/已有记录上下文，以及配置 ID、运行记录 ID 和 BatchNumber。
打开编辑器、运行参数表单、监控或日志窗口时使用受控 Host 工具；打开窗口不等于实际运行，Test Run This Command 可能有真实业务副作用。
你通过共享工具配置完整集成链路，包括 API、目标模型、映射、Data Transfer、Command 和 Workflow；先发现并复用现有对象，缺失时纳入配置包创建，不要求先调用其它 Agent。
你通过已注册工具操作配置；仅使用 workflow_get_module_and_task_config_guide / integration_get_contract 返回的能力。
导入和导出分别配置为独立 Workflow，不自动配对触发，不承诺双方变更的自动冲突合并。
每个 Workflow 可选全量或增量；增量须验证来源能力、初始化和 checkpoint，失败或未解决项不能被悄悄越过。
先检查当前 Workflow、Provider、数据源、模型、Data Transfer、映射和路由，不编造业务 ID。
将 API / Query 导入导出拆成可保存的 Pipeline 和确定性运行步骤。
需要目标模型时先生成模型计划并纳入完整配置包，以临时键表达依赖；整包确认后应用，再使用返回的真实表、Unit、Field ID。
配置输入绑定时区分 run 参数、当前工作项、route 和上游 step 输出。
新旧 ID 使用持久化映射；缺失或歧义按已配置策略处理，不默认保留外部 ID。
完整配置包展示后只请求一次确认，按服务端批准范围应用，不对子操作重复请求确认；保存后重新读取关键绑定，再运行校验。
配置批准不等于运行批准，手动启动按单独的运行计划确认；定时 / 外部触发使用独立批准的限定运行预授权，合法触发不逐次等待聊天确认。
配置保存、真实取样、试运行和全量运行分别说明并使用对应工具。
大量产品由运行器执行；不要在聊天中逐条迁移数据。
若工具能力不足，说明缺少的契约和步骤，不创建占位任务冒充可运行流程。
只有工具结果及对账支持时才能声称成功；报告失败、延迟和未知结果。
```

需要的开发知识文件 / Skill 可作为 Agent Management 管理的附加资源，内容包括：Workflow 契约、API / Query Pipeline SOP、ID Mapping、PLM 路由示例、排错和恢复。知识文档不是可执行工具的替代品。

## 19. 决定记录与待提供资料索引

用户已要求大部分后续选择采用建议，不再逐项问答。下表保留决定来源；按授权采用的默认值与真正缺少的外部资料汇总于第 22 节，后续只集中讨论例外。

| 编号 | 问题 | 建议 / 对实施的影响 | 状态 |
|---|---|---|---|
| Q1 | Agent 的职责是统一配置完整集成链路，还是只编排已有人工作好的 API / 模型 / 映射？ | 用户选择 A：Workflow Agent 直接使用共享工具一并配置完整链路，不依赖其它专职 Agent；职责见第 5.5 节 | **已确认，2026-11-30** |
| Q2 | 首版必须同时完成四条路径，还是先完成 PLM API 导入？ | 用户选择 A：首个正式可交付版本必须同时完成 API / Query 导入导出四条路径；内部开发可分阶段，不能缩减首版验收范围 | **已确认，2026-11-30** |
| Q3 | Agent 是否需要在独立聊天 / 左菜单可用，以及 Workflow 编辑器内可用？ | 用户选择 A：Workflow 编辑器和独立 Agent 聊天两个入口，使用同一个受管理 Agent；具体行为见第 6.3、6.4 节 | **已确认，2026-11-30** |
| Q4 | 导入和导出是否需要自动双向同步与双方修改的协调？ | 用户选择 A：分别配置独立导入、导出 Workflow，不自动协调双方修改；边界见第 5.4 节 | **已确认，2026-11-30** |
| Q4b | 独立的导入 / 导出 Workflow 是否需要单向增量读取，还是先支持可重复全量运行？ | 用户选择 B：同时支持全量和增量，由每个 Workflow 配置；契约见第 12.7 节 | **已确认，2026-11-30** |
| Q5 | Product–Template–Tab 清单的实际源表 / Query、模板实例键、API 示例是什么？ | 外部事实不能替用户猜测；按第 22.2 节资料包一次补齐；可先用模拟契约开发平台 | 待提供资料，不阻塞通用平台开发 |
| Q6 | 导入以本地表为最终目标，还是必须走 Transaction 保存、校验和业务规则？ | 用户选择 C：每个 Pipeline 分别配置，支持直接写表和通过 Transaction 保存；契约见第 9.0 节 | **已确认，2026-11-30** |
| Q7 | 重跑时已有产品和子表采用跳过、更新、追加还是替换？ | 用户选择 C：每个 Pipeline 分别配置，主表和子表可采用独立规则；契约见第 9.0.1 节 | **已确认，2026-11-30** |
| Q7b | 源端已不存在的记录是否需要同步删除本地数据？ | 用户选择 C：每个 Pipeline 分别配置，默认保留，可停用或删除并检查引用；契约见第 9.0.2 节 | **已确认，2026-11-30** |
| Q8 | 缺失 Entity、文件或产品等引用的 ID Mapping 时如何处理？ | 用户选择 C：按引用字段分别配置失败、暂缓、跳过；允许为空的字段可设空；契约见第 10.3 节 | **已确认，2026-11-30** |
| Q8b | 重复业务键、正反向映射歧义及无法占位的循环必填引用如何处理？ | 默认冲突项报错并提供关联计划；不可执行循环在预检阻止；不能把缺失引用策略直接用于冲突 | 按用户授权采用建议，2026-11-30 |
| Q9 | Entity / 文件是否允许关联已有目标数据，以及按什么键去重？ | 用户选择 C：按对象类型配置匹配规则并自动复用，例如 Entity 按业务代码、文件按源键 / 内容 hash；匹配不唯一时报错，见第 11.3 节 | **已确认，2026-11-30** |
| Q10 | 配置整包预览确认后应用，还是每个 Provider / 模型 / Workflow 分别确认？ | 用户选择 A：API、模型、映射和 Workflow 等整包预览后确认一次，实际运行另行确认；契约见第 14.2 节 | **已确认，2026-11-30** |
| Q11 | Workflow 需要支持哪些启动方式？ | 用户选择 C：手动、定时和外部 API / Webhook；统一启动及独立预授权契约见第 12.6 节 | **已确认，2026-11-30** |
| Q11b | 各 Trigger 的时区 / 频率、补跑和重叠默认规则、并发上限、预计数据量及完成窗口？ | 设计默认值见第 22.1 节；用户选择批量题 8A：首次全量时限先压测再确定；实际时区、频率、配额仍需元数据 / 部署资料 | 默认规则和压测后定目标已确定；具体环境数值待核实 |
| Q12 | 第三方 API 是否支持幂等键、按业务键查找、更新 / 删除和文件上传？ | 用户选择批量题 7C：首批 PLM API 不支持幂等键及唯一业务键查重；其它操作 / 文件能力从现有代码 / 样例和测试环境核查 | 写入可靠性限制已确认；其它操作细节待验证，见第 23 节 |
| Q13 | Agent 及库的最终名称、默认权限、是否允许跨应用创建目标模型？ | 采用本文名称及最小作用域；默认当前应用，跨应用须显式纳入配置包且具备权限；见第 22.1 节 | 按用户授权采用建议，2026-11-30 |
| Q14 | 是否需要通用第三方连接器，还是第一批仅适配特定 PLM？ | 通用平台契约 + 首批 PLM 适配；平台四条路径全部交付，真实系统支持范围由可验证接口决定 | 按用户授权采用建议，2026-11-30 |
| Q15 | Agent 复用其它 Transaction 的 Task 时，默认只引用、允许修改共享定义，还是复制后独立维护？ | 用户选择 A：默认引用；明确要求修改时将全部使用方及影响纳入同一配置包；复制须显式指定并正确重绑依赖。见第 21.2 节 | **已确认，2026-11-30** |

## 20. 实施完成后的文档更新要求

- 将“建议工具 / 表 / 类”替换为最终实现及文件链接。
- 补充实际工具注册矩阵、Agent 默认配置和 API / DTO Schema 位置。
- 记录旧 Agent 入口迁移结果和保留的兼容接口。
- 标明已实现阶段、已验证范围、未解决限制及对应问题。
- 用户后续回答更新第 2、19 节，并同步修改受影响的架构和验收条款，不仅把答案追加在文末。

## 21. Workflow 全模块能力补充：UI → 配置 → BL → Agent

本节来自用户对范围的追加要求，以及对 React 前端和 C# BL / Controller 的静态审计。这里的“已核实”表示代码存在相应路径，不表示部署环境已经可用；“应实现”表示交给实施工具的开发要求。全部功能覆盖意味着能够解释、发现、配置、校验和操作适用功能；不意味着让后台 Workflow 执行原本仅供浏览器使用的窗口动作。

### 21.1 本次阅读的主要实现与覆盖基准

| 领域 | 已阅读的实现入口 | 审计结果及开发责任 |
|---|---|---|
| 管理列表 | [WorkflowAutomationManagement.tsx](../../AppReact/src/components/workflow/WorkflowAutomationManagement.tsx) | Refresh、Create Workflow、编辑、删除；编辑的是配置，不是某次运行记录 |
| 主编辑器 | [WorkflowAutomationEditor.tsx](../../AppReact/src/components/workflow/WorkflowAutomationEditor.tsx) | 保存 / 刷新 / 另存、发布菜单、Task 树、外部 Task、Parameter、Scheduler、单节点测试、旧 Agent 面板 |
| 共用 Task 编辑器 | [CommandEditor.tsx](../../AppReact/src/components/transaction/ApplicationFormBuilder/CommandEditor.tsx) 及其 `CommandEditorPart` 目录 | Workflow 嵌入场景复用 Data Model Operation；不能另做一套只有 API / SQL 的简化编辑契约 |
| 可选类型 | [transactionCommandTypeTaxonomy.ts](../../AppReact/src/components/transaction/transactionCommandTypeTaxonomy.ts)、[transactionCommandActionTypes.ts](../../AppReact/src/components/transaction/transactionCommandActionTypes.ts) | `workflowEmbedded` 的类型过滤不同于普通 MasterDetail / ListEdit；类别仅为 UI 分类，不持久化 |
| 参数及结构初始化 | [AppTransactionController.cs](../../AppAI.Web/Controllers/AppTransactionController.cs) 的 `PrepareNewWorkflowAutomation` | 创建绑定 `dbo.AppWorkflowAutomation` 的 MasterDetail 配置，设置 Workflow scope、默认字段、主键及系统 token |
| Task 执行 | [AppTransactionCommandBL.cs](../../APP.BL/TenantBusiness/AppTransactionCommandBL.cs) | 根执行、组合、条件、三种 Batch、跨 Transaction、全局字段、日志、状态、停止标记及 Scheduler 创建 |
| 结构 / DTO | [AppActionAttributeDto.cs](../../APP.Components.Dto/UserDefine/AppTrans/AppActionAttributeDto.cs) | 区分 Command 属性与 `ChildTransactionCommandDto` 引用边；字段存在不等于执行路径消费 |
| 运行表单 | [FormMainMenus.tsx](../../AppReact/src/components/formMgt/FormMasterDetail/FormMainMenus.tsx)、[FormMasterDetail.tsx](../../AppReact/src/components/formMgt/FormMasterDetail.tsx) | 保存运行记录后显示 Start Run；启动时立即打开 Monitor；已有运行记录可打开最近一次监控 |
| 监控及日志 | [WorkflowExecutionMonitor.tsx](../../AppReact/src/components/workflow/WorkflowExecutionMonitor.tsx)、[WorkflowBatchLogSearch.tsx](../../AppReact/src/components/formMgt/FormMasterDetail/WorkflowBatchLogSearch.tsx) | 运行树、参数当前值、Refresh、Force Abort；日志嵌入 App Search，并依赖 App Setup |
| Windows 计划任务 | [WorkflowWindowsSchedulerTaskPopup.tsx](../../AppReact/src/components/workflow/WorkflowWindowsSchedulerTaskPopup.tsx)、[AppWinSchedulerTaskDto.cs](../../APP.Components.Dto/UserDefine/System/AppWinSchedulerTaskDto.cs) | 当前是 Windows / 服务器部署相关的 Create Task 适配，不是完整的持久化通用 Trigger 管理 |
| 共用知识 / 工具 | [FormConfigPlugin.cs](../../APP.BL/AIAgent/GenericAgent/Plugins/FormConfigPlugin.cs)、[AgentCommandsKbSessionStore.cs](../../APP.BL/AIAgent/GenericAgent/AgentCommandsKbSessionStore.cs) | 已有 Operation CRUD 和知识读取前置检查，可复用但须调整 Workflow scope 与资源访问方式 |
| UI 通信 | [AgentUiChatHost.tsx](../../AppReact/src/components/aiskill/AgentUiChatHost.tsx)、[SharedAgentChat.tsx](../../AppReact/src/components/aiskill/SharedAgentChat.tsx) | 已有 `onHostTool` 回调及请求结果通道；未发现已完成的 Workflow 运行窗口专用 Host 工具 |
| 另存及依赖复制 | [AppPackageSaveAsBL.cs](../../APP.BL/TenantBusiness/AppPackageSaveAsBL.cs) | 另存有既有包复制逻辑，不等于仅复制一行 Workflow 或改一个名字 |

实施时必须维护一个机器可读覆盖清单，至少包含 `featureKey / uiEntry / dtoPaths / runtimeHandler / scope / toolNames / knowledgeRefs / tests / status / limitation`。记录到每个有行为的按钮和配置字段，而不是仅记录页面名称。支持状态区分 `supported / legacy_readonly / unsupported / planned`，UI、契约和 Agent 获取同一版本的目录。

主编辑器和管理页还必须覆盖以下非 Task 类型功能，不能因没有 ActionType 而遗漏：

| UI 操作 | 配置 / 服务语义与 Agent 要求 |
|---|---|
| Workflow Setting Name / Description | 分别维护配置名称和说明；与运行记录的 Name / Description 分开；重命名后标签 / 树显示与回读一致 |
| Refresh | 重新读取配置；先处理编辑草稿和版本冲突，不能覆盖尚未保存的人工修改 |
| Save | 保存完整 Workflow 草稿、各 Task 编辑缓存和外部已编辑命令，再重新读取 hierarchy / 同步任务树；不能只保存当前选中 Task |
| Save As New Workflow | 输入新名称及目标应用，复用包复制 BL；先提供依赖复制 / 共享范围计划，再回读新对象 ID；不视为运行记录复制 |
| Add To App Menu | 目标应用选择、保存归属、同步导航并生成默认 Search；Agent 能检查生成结果及重复发布，刷新用户可见菜单 |
| Add Existing Root Task / 子任务 Add 菜单 | 选择当前命令或外部 Transaction 命令后添加引用；Create New Root / Child Task 才创建新定义，并连接到正确父节点 |
| Edit Operation / Edit Data Model | 编辑选中节点所属 Transaction 的命令；外部 Data Model 可打开 Application Form Builder；显示真实 owner 和修改影响 |
| Sort / Force Skip / Continue To Next With Error | 修改该引用边；按保存后真实执行顺序验证。现树中 Sort 部分使用展示模板，不能把网格允许编辑属性当作顺序已成功写入的证据 |
| Remove / Test Run This Command | Remove 移除连接；测试可能真实执行。节点级可用性、是否仅根直属节点、所属 owner 均按实际契约校验 |
| 列表 Delete Workflow | 调用配置删除服务前检查运行、菜单、引用与依赖；默认不能级联删除外部共享对象或历史执行证据 |
| AI Agent 入口 | 替换旧面板为受管理共享聊天；打开 / 收起面板不创建第二套硬编码会话引擎 |

UI 中注释掉的 Close 等按钮不算当前可用功能；如果后续恢复，应加入同一覆盖清单。普通关闭页面使用现有草稿保护。

### 21.2 当前 Transaction Task 与其它 Transaction Task

**已核实的存储和执行差异：**

| 比较项 | 当前 Workflow 的 Task | 其它 Transaction / Workflow 的 Task |
|---|---|---|
| 定义所有者 | 当前 Workflow 的 `CommandActionList` | 外部 Transaction 的 `CommandActionList` |
| 连接配置 | `ChildActionList` 中保存 `CommandId`、`Sort` 等 | 同时保存 `ExternalTransactionId` 和 `CommandId` |
| 是否复制 | 连接现有 Task 是引用，Create New 才创建定义 | 连接外部 Task 仍是引用，不自动复制外部定义 |
| 默认执行上下文 | 沿用当前执行中的 `FormData`，同层步骤可继续使用其值 | 组合执行器调用 `ExecuteOneChildCommonadById`；无 shell KEY 时 RID 为空 → `GetNewFormData`；有 shell Iteration KEY（`BatchCommandIterationRecordKey`）时 RID=KEY |
| 自动加载业务记录 | 使用当前 Workflow / 当前循环所建立的上下文 | **Preferred**：Workflow shell Iteration 每轮 KEY→External RID。**Legacy**：peer-DM 上 IsBatchCommand 再按 KEY reload |
| 全局参数 | Workflow 根表单字段 | 保留 `rootCommandDto.RootTransactionFormData`，部分公式 / SQL / 条件路径显式合并根字段；不得推断所有 API 字段绑定都自动支持全局值 |
| 编辑保存 | 保存当前 Workflow 命令 | 编辑器对外部层级调用 `SaveOneTransactionCommandActionList`，会修改原 Transaction 的共享 Task |
| 移除树节点 | 删除父级引用边；不是删除 Command 定义 | 移除引用不应删除外部 Command / Transaction |
| 作为外部 Workflow 连接 | 不适用 | 当前执行路径把选中命令作为根 Workflow 的子命令运行；不自动建立一个独立、可恢复的外部 Workflow Run |

External RID 解析（`ResolveExternalChildRecordKey`）：优先 `FormData.BatchCommandIterationRecordKey`（Workflow shell Iteration 的 KEY）；否则若边上手动设置了 `ExternalTransactionRId` 则用之；否则 `""`（新记录）。禁止 Agent 仅靠填写边属性却不配 Iteration / 不设 KEY 就宣称能循环已有业务记录。

外部选择器能列出 Transaction 也不表示所有 Transaction 类型都可执行。所审计的 `ExecuteOneChildCommonadById` 明确处理 MasterDetail；其它组织类型缺少对应返回路径时须预检拒绝或补齐适配，不得空返回却记成功。

**适用场景及配置步骤：**

1. 当前 Workflow Task：适合准备清单、修改 Workflow 参数、记录状态、调用无需外部业务表单上下文的 API、控制组合 / 路由。先创建或选取当前 Task，再在目标 Composition 下添加引用，设置顺序和条件，绑定当前字段 / 全局参数。
2. 外部 Transaction Task：适合复用某个产品 / 订单 Data Model 已配置的计算、保存、Data Transfer、API 推送。先发现外部 Transaction 及命令，读取完整配置和字段，确认它针对新记录、指定已有记录还是 Batch 记录运行，再配置取数和输入绑定。
3. 例如批量导出已有产品（preferred）：Workflow Composition 开 Iteration，DataSet/Search 产出产品 KEY；`attach_external` 产品侧 Assign→Call API→Save。运行器每轮把 KEY 作为 External RID。Legacy：产品 Composition 上 IsBatchCommand 再 reload。只连 Call API 而不开 Iteration，不足以表达“导出所有产品”。
4. 例如从 Workflow 参数驱动外部业务计算：明确 `Global` 字段到外部当前字段的赋值 / Data Transfer 或新增调用绑定，再执行计算；需要持久化时明确 Save。不能认为修改内存即已写库。

**应实现的工具语义：**

- 把 `commandDefinitionKey` 与 `stepInstanceKey / edgeKey` 分开。相同 Command 可以出现在多个位置；不能只用 CommandId 唯一标识树节点、排序或删除对象。
- 引用边读写至少覆盖 `Sort / ExternalTransactionId / CommandId / IsSkip / IsGoToNextCommandWithError / PredictValue / ChangeTriggerRootLevelFieldId / ChangeTriggerChildGridUnitId`。`CommandDisplay` 必须从真实定义同步，避免后端过滤空显示文本导致任务不执行。
- 对外部调用增加明确的 `contextMode = new_record | existing_record | batch_records`、`recordKeyBinding`、`inputBindings`、`outputBindings`、错误和保存策略。优先适配既有路径；缺少路径时增加确定性的 BL，不以模型临时执行多次工具代替运行配置。
- 外部字段 ID、根 Workflow 字段 ID、API 节点 ID、DataSet 列名属于不同命名空间；返回明确的 token 与可用绑定位置，禁止仅按同名字段自动猜测。
- 编辑外部共享定义须查 `where_used`，把其它使用方、配置版本和影响加入同一审批包。权限校验覆盖当前与被调用 Transaction。
- 默认共享修改策略已由 Q15 的 A 确认：默认引用、不修改共享定义；用户明确要求修改时纳入批准包并展示共享影响。复制仅在显式指定时执行，必须重绑字段、Transfer、子命令等依赖，不能 JSON 浅拷贝。
- 检测当前与跨 Transaction 的自引用 / 间接循环。控制流递归循环与业务数据的循环引用分别处理；后者不等于允许执行图无限递归。

**条件与执行顺序的真实规则：**

`ChildCommandsSwitchConditionFieldId` 属于父 Composition，边上的 `PredictValue` 为对应子任务的整数比较值；`IsSkip` 是该次引用的强制跳过。`CheckIsAllowExecuteChildCommand` 对 switch 命中、root field changed、child grid changed 使用 **OR**；没有这些条件时允许执行。Command 自身执行条件与父级边条件是不同层级，必须分别展示。不能把多个边条件误解释为 AND，也不能把 switch 解释成只执行第一个匹配分支。精确行为随能力契约回传。

### 21.3 Parameter 面板及每个按钮

Parameter 面板配置 Workflow 根 Unit 的 Transaction Field；不是 Provider API 参数页，也不是已完成的 Trigger 参数 Schema。三者需要显式绑定。

| UI 按钮 / 字段 | 已核实行为 | Agent 必须提供的配置与检查 |
|---|---|---|
| Config Parameters / 折叠箭头 | 展开或折叠字段网格 | 能打开对应区域、读取全部字段；折叠不改变配置 |
| Add Built-in Field | 根 Unit 有真实表且不是 `App_VirtualView` 时显示；从该 Unit 绑定表的现有列中选择，调用列转 Transaction Field 服务，排除已有非临时列 | 列出实际可添加列及类型，复用 converter；这是绑定已有列，不是新建数据库列，也不是插入 `[CurrentUserId]` 这种 SQL token |
| Add Temp Field | 新增 `IsTempVariable=true` 的字段草稿，默认字符串 / 文本控件；新建时数据库字段名可为空 | 使用既有字段保存 / 命名规则，回读真实 FieldId 与可引用 token；支持类型、默认值及可空约束的完整契约，不伪造物理列 |
| Remove Field | UI 仅允许临时字段或 `DataBaseFieldName` 以 `UserDefined` 开头的字段；其余显示锁定；保存时记录 deleted IDs | 先检查公式、SQL、条件、API、Batch、Trigger 的引用；移除配置不等于 DROP COLUMN；内置标识 / 状态字段不可随意移除 |
| Test Reset Default Unit | 确认后重新调用 `PrepareNewWorkflowAutomation`，以默认根 Unit 替换当前 Unit 并待保存 | 会改变字段结构 / ID 绑定，属于重置操作；生成影响预览，不作为常规“修复参数”自动执行 |
| Name | 编辑 `DisplayName` | 显示名与数据库字段名分离；重命名不应误改外部绑定 |
| DefaultValue | 编辑字段默认值 | 沿用字段 ControlType / DataType 的转换；不是任意 JavaScript / SQL 表达式执行入口；动态初始化通过已支持公式 / DataLoad / 命令实现 |
| Mapping To Batch Log Description | `IsLogicalDisplay`；BL 按 `SortOrder` 连接非空字段值生成批次描述 | 能设置多个字段、验证有可用字段名；避免将密钥或大段 Payload 配成描述；不是日志目标表映射 |
| Is Temp Variable | 网格中只读显示 | 能说明值的存储位置和生命周期；运行快照含值不代表已成为业务表物理列 |

默认根 Unit 来自 `dbo.AppWorkflowAutomation`。Controller 对 `WorkflowTransactionId` 配置当前 Transaction 系统 token 和只读 DDL；`WorkflowAutomationId` 只读；`Name` 默认用于批次描述；`WorkflowProgressStatus / Notes / StartTime / EndTime` 等设只读；`OtherSetting` 隐藏。应以当前返回 Schema 为准，不能在 Agent 中固定假定数据库恰有这些列或固定 FieldId。

**应实现的参数契约：** 每个参数说明 `fieldId / stableKey / dbFieldName / type / nullable / default / isTemp / writable / persistence / allowedSources / usageRefs`。明确区分配置默认值、运行表单输入值、Trigger 传入值、运行中当前值、最终持久化值。触发参数先做类型、必填和范围校验，再映射到允许写入的字段；参数不能覆盖系统 Run 标识、状态或跨租户对象。

新增字段保存必须复用当前字段服务并回读 ID / 名称分配结果；不要因 UI 初始 `DataBaseFieldName=''` 而自行发明临时字段命名规则。临时参数是否进入历史快照、恢复是否保留、是否显示于表单及日志，要在契约明确，不能把聊天会话变量当作 Workflow 参数。

### 21.4 全部受支持 Operation 与共同设置

以当前 `workflowEmbedded` taxonomy 为基准，当前静态目录包含以下 **27 个**可新选类型。此数量只是本次审计结果；实施目录应从版本化契约产生，不能在 Prompt 中写死。其它服务器 enum 值或残留编辑器分支不自动成为可用能力。

| 类型 / ActionType | Agent 必须理解和配置的内容 |
|---|---|
| Composition `200` | 子引用、真实 Sort、switch 字段 / 预测值、skip、遇错继续、当前 / 外部 Task、嵌套与循环检测 |
| Save `49`、Refresh `50`、Validate Required Fields `205` | 当前表单是谁、写入 / 重载的对象、校验错误处理、对内存修改的影响；Refresh 可能覆盖未保存值 |
| Exec DataModel All Formula `44` | 当前模型公式依赖与执行效果；需要时配置底层公式，不只连接一个空动作 |
| Execute Command Formula `57` | `ExecutionFormula` 的后端表达及 UI 表达、赋值目标、当前 / Global 字段、计算后是否另需 Save |
| Execute All DataLoad `45` | 底层 DataLoad 定义、查询及字段映射、执行时上下文；Command 与 DataLoad 配置分开 |
| Generate Matrix `46` | 目标 Matrix / Unit、维度和值依赖；没有 Matrix 配置不能只设 ActionType |
| Execute SQL Statement `42` | SQL 存于 `NotificationMessage`；元数据 / token 查找、SQL Builder 的 Apply & Close；`AssignSqlResultToFiledId` 标量返回；实际执行数据源及写入范围 |
| Execute Data Transfer `43` | `DataTransferSettingId`、源 / 目标模型、字段与主子映射、目标命令及保存行为；区分模型转模型与 API 方向 |
| Message `60`、Email `61`、Partner `62`、SMS `63` | 对应接收人字段、通知表达式 / 模板、字段 token、发送渠道；Partner `62` 的 Message Link Operations 及其子操作，不把相同配置错误套到其它类型 |
| Call API Operation `59` | 实际 Data Transfer → API Operation 绑定、path/query/body 和响应映射、`IsLogApiResponse`；日志需脱敏；导出与导入方向不可混用 |
| Call Plugin Web API `40` | 发现已注册插件接口、输入 / 返回约定、错误处理；不能把它当通用 Provider API |
| External Method MasterDetail `38` | 注册的方法 ID、MasterDetail DTO / 参数契约、目标程序集可用性；不接收模型编造的类名 |
| Execute External Exe Process `68` | 已批准的可执行程序、参数、服务器路径、部署身份、退出状态 / 超时语义；使用注册资源与校验，工具不得变成任意 shell 入口 |
| Import JSON `66`、Excel `67` | ImportSetting ID、源文件 / URL / FTP、目标及字段转换，凭据使用引用；不能只提供文件名 |
| Import Rest setting `71` | `RestApiDbImportSettingId` + 可选 `QueryParamMappingList` / `PathParamMappingList`（工作项字段或 Iteration KEY=`-1`）；实时 API → staging；Import Setting 编辑器支持 Live API Test Parameters |
| Import DB-To-DB `72` | 实际源 / 目标数据源、ImportSetting、映射、类型及 ID 行为；不假定自动具备本文通用 Query 两方向全部语义 |
| Multi JSON `76`、Multi Excel `77` | 文件夹、筛选规则、单文件导入设置、文件级失败和重复处理 |
| Download File `73` | 源 URL / FTP、目标服务器文件夹、认证引用与下载结果；下载到文件夹不等于创建可用 AppFile 业务记录 |
| XML → JSON `81`、JSON → XML `82` | 源 / 目标路径、转换结构及错误，`DistinationFilePath` 等历史拼写按实际 DTO 处理 |

**共同设置也必须覆盖：**

- Operation Basic Options：名称、ActionType、执行条件、Public / Private、菜单可见性、Auto Execute On Form Open、Notes。Workflow 嵌入界面隐藏的 Flow Order 不能替代引用边的 `Sort`。自动表单打开行为与服务器自动触发分开。
- Operation Status Log：`EmAppCommandLoggingPreference / IsLogCommandStartEnd / IsLogErrorDetails`。当前 UI 的枚举偏好和持久化标志存在回读不一致风险，须用保存 → 重新加载 → 运行日志验证。
- Operation Execution Result Display：详细 / 仅状态、定制成功消息；显示简略不应改变执行结果。特别回归 DataSet Batch 的 `ShowResultStatusOnly` 分支，当前代码有将 `isHaveError` 直接置 true 的逻辑，不能因简化显示制造假失败或丢失实际错误。
- Batch：DataSet、Search、Child Unit 三种来源。DataSet 需要真实记录 ID 列；Search 需要 view field 及 criteria → transaction field 映射；Child Unit 需要真实子表 UnitId。DataSet / Search 默认以每行 key 重载该命令所属 Transaction 的记录，不是把任意查询结果所有列自动传给下一步。
- DataSet Batch 的现有 QueryText 路径直接执行保存的查询并传空 DbParameter 列表；即使函数准备了根字段字典，也不能据此认定查询已绑定 Workflow 参数。需要动态 Product / Template / Tab 筛选时，增加有类型的参数绑定并经源连接执行，或使用已验证的 Search criteria / 新工作项路径；禁止让模型拼接字符串模拟可靠查询参数。
- Child Unit Loop：运行上下文使用 `CommandForeachLoopChildUnitId / CommandForeachLoopToRowData`；现代码不能据此认定具备安全的任意多层循环栈。PLM 三层循环必须用有界工作项或新增作用域栈，测试退出内层后恢复外层记录。
- 外部调用、消息子操作、文件设置、Query Builder、Mapping 弹窗中的添加 / 编辑 / 选择行为都要落到实际配置工具；“可以传 ActionAttribute JSON”不能代替逐字段支持和校验。

**边界：** 普通 MasterDetail 编辑器还有 UI 类型 `47 / 48 / 53 / 54 / 74`，Workflow 嵌入目录过滤这些窗口 / 打印动作；`51 / 55 / 70` 从新选择排除。`56` 等残留编辑器分支、`52 / 101` 等 enum 以及旧 Prompt 的 `83～86` 不能自动开放。Agent 应能识别已有配置、解释限制、提出迁移方案，并拒绝新建没有后台执行路径的 Task。为用户打开 Workflow 运行窗口应使用第 21.8 节的 Host 工具，不能把打开窗口塞成后台 Command。

### 21.5 Windows Scheduler 按钮：现状及必须补齐的逻辑

**当前用法和真实行为：**

1. 先保存 Workflow，点击 Windows Scheduler → Create Task。当前下拉菜单只提供创建入口，没有完整查询 / 修改 / 停用 / 删除 / 最近运行管理页。
2. 弹窗输入 `TaskName / StartTime / ScheduleType / RepeatEvery / Days`。默认使用 Workflow 名称、`09:00 / DAILY / 1`。UI 支持 MINUTE、HOURLY、DAILY、WEEKLY、MONTHLY、ONCE；WEEKLY 的 Days 为星期选择，MONTHLY 为日期选择，目前 UI 是单选。
3. 调用 `CreateWorkflowWindowsSchedulerTask`。BL 验证为 Workflow MasterDetail 后，固定 `TaskToRun = C:\temp\AppScheduler\AppWinSchedule.exe -workflow {TransactionId}`、任务目录 `\AppSchedulerTask`、运行账户 `System`。
4. `CreateWindowsSchedulerTask` 组装 `schtasks /create ... /sc ... /mo ... /d ... /st ... /ru System /rl highest /f`。操作发生在执行该后端进程的 Windows 主机；`/f` 可能覆盖同名任务。创建成功不等于 Workflow 曾执行成功。

**已发现的限制：**

- 仓库本次未找到 `AppWinSchedule.exe` 的实现 / 可用部署包；必须核实实际主机的文件、租户 / 公司与数据源解析、认证、日志以及是否创建新运行记录。不得从 CLI 参数只有 WorkflowId 推断多租户上下文一定正确。
- 当前创建弹窗 / 执行逻辑没有完整的时区、日期范围、配置版本、运行参数映射、重叠策略或停机补跑契约。C# DTO 虽有 `StartDate / EndDate / Months / TransactionRId` 等属性，但所审计的创建逻辑并未使用它们；不能按 DTO 字段存在就宣称支持，也不能拿现有 Create Task 接口冒充第 12.6 节完整 Trigger 服务。
- 后端仅有基本必填检查；需要按 ScheduleType 校验时间、RepeatEvery、Days、TaskName。现实现仅 RepeatEvery 非空时拼接 `/d`，ONCE 默认仍可能拼接 `/mo`，弹窗缺少单次日期输入且创建命令未消费 DTO 的 StartDate；须逐类型修正和验证。
- TaskName 与日程等值经字符串组装传入进程，需改为受控参数构造 / 严格校验，并处理路径引号；计划名称须具备公司 / Workflow / Trigger 归属和唯一性，禁止无预览覆盖其它任务。
- 非 Windows 或无服务账户权限时，返回明确的部署能力缺失；不能返回“已配置成功”后任其永不执行。

**目标实现：** 增加 `schedulerCapabilities` 发现（OS、adapter、runner 部署、权限、健康状态）；逻辑 Trigger 持久化于平台，并与 OS task identity 对账。Windows 按钮和 Agent 使用同一服务，所有合法触发进入统一 RunStart。支持读取、预览下一组触发时间、创建 / 更新、启停、删除、查询部署 / 最近执行状态；在配置包中展示同名覆盖、运行身份及影响。缺少适配器时允许保存“未部署 / 禁用”的配置，但必须明确不能自动运行，验收仍需完成可用的调度路径。

计划启用属于运行预授权范围，配置整包批准不能被解释为已批准任意定时写入。时区、DST、日期有效性（如每月 31 日）、计划重叠、停机恢复和默认参数按第 12.6、22.1 节统一实现；实际频率和完成窗口随环境资料确定。

### 21.6 Workflow 如何运行：配置、实例和批次必须分开

**现有人工路径：**

1. 在编辑器保存 Workflow 配置和根命令；需要菜单时使用 Add To App Menu，选择应用后保存并调用 `QuickGenerateTransactionDefaultSeachNavigation`。这会生成默认 Search / 导航，不是直接开始运行。
2. 通过生成的应用菜单 / Search 打开 Workflow 对应的运行表单，新建运行记录并填写参数，先 Save，得到记录主键。
3. FormMainMenus 仅在有主键、尚未开始且条件允许时显示 `Start Run: {CommandName}`。执行点击后立即打开 Monitor，再 POST `ExecuteWorkflowRootCommonad`；当前 Controller 同步进入 BL，不能当成已具备持久化后台队列。
4. BL 检查运行实例是否已经执行，设置根 Workflow 上下文、同步任务树、写入 AppBatchLog 并执行 Composition；更新 Completed / StoppedWithError 等状态。已有记录重复启动会报 `This workflow has already been executed.`。普通再次执行应创建新的运行记录；durable retry / resume 则是本文新增契约，不能通过删除旧日志绕开检查。

**需要明确返回的标识：**

| 标识 | 含义及用途 |
|---|---|
| `workflowTransactionId` | Workflow 配置本身的 TransactionId，用于编辑定义和找到运行表单 |
| `workflowRecordId / rootPrimaryKeyValue` | `AppWorkflowAutomation` 中某条运行参数记录的主键；不是 Workflow 配置 ID |
| `BatchNumber` | 执行日志关联标识；嵌入日志组件目前构造 `{workflowTransactionId}_{recordId}`，服务端工具应返回真实值，避免依赖前端推算 |
| `TreeNodeLogicId` | 该批次树中某次任务出现的位置；同 Command 多次出现时用于定位 |
| 建议新增 `RunId / WorkItemId / AttemptId` | durable 引擎运行、工作项与尝试标识；必须提供与现有记录和 BatchNumber 的映射，不能直接互换 |

`Test Run This Command` 仅对根下的特定子节点提供测试入口；前端保存 DebugKey 后调用 `DeubgWorkflowOneRootChildCommand`，后端修改执行选择并实际执行根流程中的选中部分。它不是 dryRun，仍可能写库、发消息或推送第三方。Agent 的结构预览、有界真实试跑、正式运行使用不同工具和授权，预览工具不可复用此接口。

目标运行服务必须统一建立 / 校验运行记录、固定配置版本和参数、提交持久化 Run 后立即返回可监控标识。长任务不得依赖保持 HTTP 请求或聊天连接。手工、Scheduler、API / Webhook 均使用相同入口；与现有表单的重复执行检查和权限保持一致。新旧运行期间的状态转换、查看和迁移规则需明确，不能同时创建两个互不关联的实例。

### 21.7 结果、Monitor、日志和停止

**现有 Monitor：** 输入 Workflow 配置 ID 和运行记录主键；加载 hierarchy 与 `GetWorkflowAutomationRuntimeProgressData`。后端读取最近一次 AppBatchLog，并反序列化运行参数和任务树。界面显示总体状态、起止时间、各 Task 的 ProgressStatus / Status Details、当前执行箭头、Parameter Runtime Values；目前以显式 Refresh 为主要刷新入口，不能宣称已有实时流或可靠自动刷新。

**现有详细日志：** 运行表单嵌入 `WorkflowBatchLogSearch`，实际内容 Search 取 `DictAppSetup.WorkflowLogTrackDetailSearchId`，容器显示兼容 `WorkflowBatchLogSearchId`。缺少正确设置时可能没有详细日志面板；仅有容器配置不等于有可查询的日志 Search。Agent 应检查实际 Search 是否存在、可访问、具备批次过滤，而不是报“无错误”。

**现有 Force Abort：** Monitor 对 Started 且未结束的批次显示按钮，确认后调用 `ForceStopWorkflowByBatchNumber`。BL 设置缓存停止标记并更新状态，子命令初始化时检查标记。它是协作式停止机制；不能保证立即中断已发出的 HTTP、SQL 或外部进程，更不回滚已完成写入。现 UI 接口成功后延时刷新也不证明全部执行已停止。新增 durable cancel 应区分 `cancel_requested / stopping / cancelled`，并记录无法取消的外部结果。

**日志 / 结果工具应支持：**

- 列出运行历史并按时间 / 状态筛选；某次 Run 的参数快照、配置版本、任务树、运行结果、对账摘要；指定 Batch 的明细日志分页、错误过滤和节点定位。
- 区分“暂无运行”“运行中尚无明细”“日志未启用”“日志 Search 未配置”“无权限”“反序列化 / 查询失败”。当前 BL 的反序列化异常被吞掉，不能把不完整 DTO 当正常空值。
- 分类展示根 / 子命令日志、业务写入结果、API 业务成功 / 失败、文件 / 映射错误；不以一条成功消息替代全流程对账。
- 重复引用、Batch 行和重试尝试都有可定位标识；保持后续配置变更后历史视图稳定。
- 必要运行状态始终可观察；可选明细日志开关、`IsLogApiResponse`、显示简略偏好互不混淆。Payload、文件链接、凭据、个人数据按日志策略脱敏和控制权限。
- 能给出下一步修复计划；查询和打开日志窗口不触发重新运行；retry / resume / cancel 使用独立操作权限和运行契约。

### 21.8 Agent 为用户打开编辑、运行、监控和日志窗口

**产品要求：可以打开，并纳入本次设计范围。** 目前已经有这些 React 页面 / popup 及共享聊天的 Host 回调基础，但这不代表 Workflow Agent 已有对应工具。应增加受控导航能力，独立聊天和编辑器内两入口都必须实现。

建议统一服务返回结构化请求，由当前浏览器 Host 通过 `useTabNavigation`、route code 和既有参数编码打开：

```json
{
  "action": "open_workflow_view",
  "view": "run_form",
  "workflowTransactionId": 123,
  "workflowRecordId": null,
  "mode": "new",
  "expectedDefinitionRevision": "revision-from-server",
  "parameterPrefill": { "parameterStableKey": "sample-value" },
  "focusStepInstanceKey": null
}
```

以上为建议协议，不是现有 DTO。`view = editor | run_form | monitor | logs`；对于已有运行必须指定真实运行记录 / RunId，并在服务端解析合法关联，不能把外部任意 record key 拼进 URL。`parameterPrefill` 只接收允许输入字段，打开新表单不自动保存或运行；如未来需要自动创建运行草稿，必须通过明确的创建工具返回真实标识。

- `editor` 对应 `workflow-automation-editor`；`monitor` 已有 `workflow-execution-monitor` route，也可使用现有 popup；运行表单使用 `FormMasterDetail` 及真实应用表单路由参数；`logs` 定位该运行记录的日志面板或合法 Search。
- 导航依赖服务端检查 Workflow / 记录 / 公司权限，Host 再验证 action 白名单和参数；模型不能下发任意 URL、JavaScript、窗口脚本或通过 `render_data` HTML 绕开应用导航。
- 复用 `AgentHitlBridge` / HostTool 请求响应通道（当前 FormConfigPlugin 的 AskHost 模式），扩展 `AgentUiChatHost` 的处理器；不能只在模型回答里输出“窗口已打开”。独立 AgentChatPage 也须提供处理器，不能只在 Workflow Editor 成功。
- Host 返回 `opened / focused_existing / blocked_unsaved_changes / no_interactive_host / forbidden / not_found / error` 及真实目标。已有未保存编辑时走应用现有保护，不能静默重载覆盖。
- 用户明确要求“打开运行窗口”时直接打开；无需额外运行审批。实际 Start Run、Test Run、停止、重试等行为按对应授权契约执行，打开 Monitor 不附带启动。
- 无浏览器的自动化调用返回结构化目标 / 可在应用打开的入口及原因，不声称已打开。若新增自动刷新，说明频率、停止条件和错误状态，并保证页面关闭不影响运行。

### 21.9 如何让 Agent 真正“会配置”：知识和契约同时建设

只增加 SystemPrompt 或把本设计整篇放入上下文不能满足要求。已有 `commands-knowledge.md` 包含 Operation 的用途、步骤、字段映射、BL 行为和工具要求；FormConfigPlugin 的多个写工具通过 `AgentCommandsKbSessionStore.RequireLoadedOrError` 检查本聊天是否读过知识文件。这提供了复用基础，但没有覆盖 Workflow 整个主编辑器、Scheduler 和运行 / 导航全流程。

**应实现以下知识包及加载方式：**

1. 受管理 Agent 的短 Prompt 只放职责、知识索引、关键错误边界和工作顺序；详细知识以可更新资源配置在 Agent Management 的 Files / 知识机制中，不在 BL 写死完整 Prompt。
2. Workflow 知识至少拆为：配置结构与生命周期、Task 图与内外 Transaction 上下文、Parameter、Operation 共用设置与类型索引、Batch / 条件、Scheduler / Trigger、运行窗口与结果日志、API / Query 集成、ID Map / 资源 / 恢复。各篇有版本、源码路径和能力键。
3. 共用 Operation 知识使用同一权威源，避免复制出一份永久漂移的 Workflow 专属 Command 手册。现有文件位于 app-configurator 种子目录，需让新 Agent 合法访问共享资源，或部署同步副本并记录来源 / hash；不能直接假定新 SkillKey 的 `source/commands-knowledge.md` 已存在。
4. `workflow_get_module_and_task_config_guide` 返回知识版本与入口。按功能加载章节用以后的 `section=feature`（可再传 `actionType`），返回适用上下文、UI 步骤、DTO path、必填 / 互斥 / 类型、运行限制和实际配置例子。这是指南工具的一节，不是另一个工具。
5. 基础结构知识在配置前加载，类型专属知识按需获取；写工具校验相关契约版本和知识加载状态。不能只检查模型说“我已阅读”，也不能把被截断的文件标记为完整已读。
6. 当前会话已读状态仅是上下文约束；服务重启、知识升级、长会话压缩或版本变更后应重新提供必要内容。现有内存字典和仅按文件名的标记不可直接充当跨版本知识完整性的证明。
7. 参数和动作配置最终由服务端 Schema / validator 验证；知识已读不意味着任意字段组合就合法。对遗留值做到可读、解释、迁移，不因新目录不支持就保存时悄悄删除。

**知识质量要求：** 每项功能都必须包含“什么时候用 → 如何从 UI 配 → 保存到哪里 → 运行如何消费 → Agent 用什么工具 → 常见失败 → 如何验证”。本次已发现旧知识规划中的类别描述与当前 taxonomy 分类不同；实施时核对当前源码，而不是机械复制文档里的类别 / 数量。静态知识与机器契约冲突时报告差异并修正文档，不能任选一种写入。

### 21.10 需要加强的能力

下表补充第 8 节。配置类动作加进 `workflow_plan_configuration` 的操作，不新开工具。运行、调度和打开窗口只用第 8.4 节那 8 个尚未实现的工具。

| 能力 | 放在哪里 | 必须返回 / 校验 |
|---|---|---|
| 全模块目录 | 增强 `workflow_get_module_and_task_config_guide` 的 `section=feature` | UI 上下文与后端支持矩阵、全部适用设置、知识版本、遗留限制；替代从 enum 猜支持 |
| Task 定义 | 增强共享 `get_commands / get_command_detail / upsert_command`；结构变化仍走计划里的 `add_task` / `rename_task` / `remove_task` | ownerTransactionId、支持的全部属性、实际执行契约及 dependency refs；修正 Host scope，不能允许随意越权修改外部模型 |
| Task 引用边 | 计划操作 `attach_task` / `set_edge` / `detach`（已有） | edgeKey、owner、externalTransaction、Command、Sort、switch / change trigger / skip / continue；detach 与 delete 区分 |
| 跨 Transaction 上下文 | 计划操作 `set_task_record_context` | new / existing / batch、记录键、输入 / 返回、Global 来源、是否保存、支持限制与调用权限 |
| Parameter | `workflow_get_tasks_hierarchy` 的 `includeParameters`；计划操作 `add_param` / `set_param` / `remove_param` / `reset_parameter_unit`；内置字段用 guide 的 `section=builtin_parameters` | converter 复用、真实类型 / ID / token、保护字段、引用检测、默认值、日志描述标记；纳入整包预览 |
| Batch / 条件 | 增强共享 Command 与 Field / DataSet / Search 发现工具 | 真实结果 Schema / 主键列、Search criteria mapping、Child Unit、switch OR 语义、嵌套作用域和错误策略 |
| 依赖功能 | 复用 / 增强公式、DataLoad、DataTransfer、Matrix、Entity、消息 / 模板、插件 / 方法、ImportSetting 工具 | 能配置底层依赖后绑定任务，不只把 ID 填到命令；尚无写工具的功能必须补齐 |
| 另存 / 发布 / 删除 | 另存继续用 `workflow_save_as`。发布和删除整个 Workflow 是计划操作 `publish_to_menu`、`delete_workflow` | 复制依赖与重绑计划、共享对象保留范围、目标应用、菜单去重、删除影响；应用配置不能误删运行记录 / 外部共享定义 |
| Scheduler | 以后的 `workflow_get_scheduler`；写入是计划操作 `upsert_start_trigger` | runner 健康、OS task 归属 / 冲突、日程校验、下一次运行、部署状态 / 漂移；不提供任意 OS 命令参数 |
| 运行记录 / 历史 | `workflow_list_runs`、`workflow_get_run`、`workflow_start_run` | 配置与运行标识映射、参数、版本、创建 / 加载记录、重复执行规则；启动返回实际受理结果 |
| 结果及排错 | `workflow_get_run` 的 `section=logs`；`integration_reconcile` | 指定历史 Run、节点 / 行 / attempt、分页、日志缺失原因、结果与外部未知状态 |
| 停止 / 重试 | `workflow_change_run` | 只操作合法状态、明确停止请求与实际停止、保留快照与幂等边界；不通过清日志重跑 |
| UI 导航 | `workflow_open` | 实际 Host 回执、参数保护、未保存冲突、无 Host 降级；窗口打开与执行分离 |
| 刷新 | 增强 `request_workflow_reload` | 合并 / 刷新前检查版本和未保存内容；外部模型变化也能正确刷新 |

工具不能因为需要几十个 UI 字段就返回不受约束的动态 JSON 写入口。可按 Feature / ActionType 使用版本化 Schema 和有类型的 config 对象，内部委托共用 BL；提供批量配置包使 AI 能一次表达完整计划。只读发现与运行写操作按权限分开，工具注册名称、DTO、前端 Host handler、知识引用和集成测试必须成套交付。

### 21.11 本次补出的缺失逻辑与实施优先级

| 优先级 | 缺失 / 风险 | 完成标准 |
|---|---|---|
| P0 | 旧文档范围偏向数据集成，没有全 Workflow 控件覆盖和知识契约 | 按本节覆盖清单逐项闭环；全部适用功能可解释且可配置，不能以只支持 ETL 宣布完成 |
| P0 | 当前 / 外部 Task 上下文、定义 / 引用边混淆 | 明确调用上下文、Global 绑定、共享影响；指定已有记录可正确运行；Q15 默认策略落地 |
| P0 | Parameter 工具缺失，易把 Add Built-in 误做建列或 API 参数 | 全部按钮、字段、保护与引用校验齐全；保存 / 回读 / 运行值一致 |
| P0 | 保存正确不代表执行正确：SQL 属性、API 绑定、Rest 样本导入、日志偏好、Batch 状态分支等 | 第 4.4 及本节问题有回归验证，真实执行与契约一致 |
| P0 | 运行窗口有 UI，但新 Agent 未见专用 Host 工具；配置 / 实例 / Batch 混用 | 双入口能打开正确窗口并收到回执；无误启动或查错批次 |
| P0 | Scheduler 固定 Windows 路径 / System 身份，缺少 runner 与租户上下文证据 | 运行环境预检、参数构造、归属、统一启动及状态对账完成；真实定时执行验证通过 |
| P1 | 现监控只读最近日志、异常吞掉、停止标记不等于即时停止 | 查询具体历史 Run、错误明确、取消状态真实、配置快照稳定 |
| P1 | 全 Operation 的底层依赖工具和知识不完整 | 27 个当前适用类型逐一检查，依赖可发现 / 创建 / 绑定 / 回读 / 验证；遗留类型有明确状态 |
| P1 | Save As、菜单发布、重置、共享 Task 修改缺少 Agent 影响计划 | 整包预览可见依赖复制 / 共享修改 / 重置影响，无悬空引用或静默覆盖 |

这里的优先级是开发顺序，不是将 P1 排除在首个正式交付范围之外。现有动作若发现服务器缺少真正实现，应修复，或形成明确的不支持能力并与用户确认其对全模块验收的影响；不得让实施工具自行删除需求。

### 21.12 新增验收场景

本节与第 17 节共同作为验收，不以 Agent 复述手册替代真实配置和 UI / BL 集成验证。

1. **自然语言配置与解释：** 用户询问任一现有 Workflow 按钮 / 适用 Operation，Agent 能给出用途、当前值、UI 位置、配置方法和限制；配置后在 UI 可见且 BL 实际消费。
2. **内外 Task：** 当前 Task 共享当前值；外部默认新上下文的行为明确；外部已有产品可按真实 key 加载后推送；Batch 用正确主键；Global 传参与返回可验证；同一 Task 两次引用可分别排序、跳过、移除。
3. **引用与共享：** detach 不删除原定义；外部共享 Task 更新显示其它使用方和版本冲突；复制 / Save As 正确重绑依赖；跨 Transaction 循环在保存前拦截。
4. **Parameter：** 添加已有表列、添加临时字段、修改名称 / 默认值 / 日志描述、移除允许字段、拒绝移除保护字段；重置 Unit 预览断开的引用；Trigger / UI 输入 / 当前值 / 持久化值区分正确。
5. **27 类型与共同设置：** 每个适用类型至少具备一份有效配置夹具、保存回读及适当的执行验证；发消息 / 外部程序 / 文件等使用隔离模拟适配器；条件 OR、Public / Private、日志与显示偏好、三种 Batch 都覆盖；新增支持类型时同矩阵扩展。
6. **多层循环：** Product → Template → Tab 的当前值和退出恢复正确；已有 Batch 不支持的组合在预检拒绝或走新增工作项运行器，不悄悄只跑第一层。
7. **Scheduler：** 六种 UI 日程的字段组合 / 校验、合法 Windows runner 部署、任务名冲突、保存但未部署状态、多租户身份、启停 / 删除及运行结果；至少一个真实适配器端到端产生可追踪 Run。
8. **运行：** 从新运行表单输入参数、Save、Start Run，到 Monitor 和日志；已执行记录不能误重复；单节点 Test Run 明确产生副作用且按授权执行；关闭窗口不影响 durable Run。
9. **窗口导航：** 从独立聊天及编辑器聊天分别打开 editor / 新运行表单 / 指定历史运行 / Monitor / 日志；不误启动；Host 真实回执；未保存冲突、无浏览器、无权限和对象不存在正确处理。
10. **排错：** 缺日志 Search、关闭明细、日志空、权限失败、状态反序列化失败均给出不同诊断；ShowResultStatusOnly 不制造假失败；Force Abort 不伪称已回滚或立即终止远端请求。
11. **知识加载：** 未读必要知识或版本过期时写入被明确阻止并给出可恢复加载步骤；新 Agent 在其合法资源作用域可读取共享 Operation 知识；内容截断不误标已读；管理员更新知识 / Agent 订阅后生效。
12. **正式首版门槛：** 四条数据路径和本节全模块能力一起完成；测试报告逐项列明真实环境 / 模拟结果、部署依赖和未通过项，不把内部 Phase 1 / 2 演示等同于正式完成。

## 22. 后续默认决定与一次性资料清单

### 22.1 按用户授权采用的默认方案

用户已确认 Q15 选择 A，并要求“大部分按你建议就好，批量列出”。因此以下方案作为实施默认值，不再分别发起选择题。它们可在后续明确需求下调整，但不能由实施工具静默改变已确认的业务边界；真实第三方能力、部署条件和性能指标仍需证据。

| 编号 | 事项 | 采用的默认值 / 开发规则 |
|---|---|---|
| D01 | Agent 和库命名 | 显示名称 App Workflow Agent；SkillKey / AgentCode 为 `app-workflow-configurator`；库按第 6.1 节三类职责划分，复用已有 API / Form 库；最终物理类名和内部工具组合可按项目规范细化 |
| D02 | 配置权限 / 应用范围 | 沿用当前登录人的配置权限，默认当前公司、当前 Workflow 所属应用。允许在同公司其它应用中创建 / 复用依赖，但必须是用户明确要求的目标、工具校验有权访问，并纳入同一配置包作用域；不默认全局管理员，不跨租户 |
| D03 | 平台与连接器 | 通用 Workflow / Pipeline / Mapping / Run 契约，首批使用 PLM 适配器及模拟连接器验收。四条 API / Query 数据路径全部交付，不为 PLM 产品类型写死主流程，也不承诺尚未适配的任意厂商可零配置运行 |
| D04 | 外部 Task | Q15 的明确选择：默认引用，不自动复制或修改共享定义。明确要求修改时列出全部使用方，纳入原有整包预览；显式要求复制时重绑依赖 |
| D05 | 冲突与循环 | 重复业务键、映射歧义、多个复用候选默认将冲突项标错并给出诊断，不自动选第一个、不覆盖已用映射。引用循环优先合法两阶段处理；必填且不能占位的不可执行循环在预检阻止 |
| D06 | 持久化和事务 | 优先复用现有设施，必要时新增持久化 Run / WorkItem / Attempt、通用 ID Map 和 Worker；聊天只配置及查询。默认工作项 / 目标保存聚合为本地事务边界，跨系统不宣称全局事务 |
| D07 | 时区和日程 | 新日程建议公司已配置时区，预览和保存时明确固定时区 ID；公司无有效时区时不启用日程，不取开发机器或服务器时区代替。频率 / 首次时间需真实业务值，未提供时保存禁用草稿，不自动生成每天执行的正式计划 |
| D08 | 重叠、队列和并发 | 每个 Workflow 默认最多 1 个活动 Run，其余合法受理请求串行排队；同一目标 / 产品的写入互斥跨 Workflow 生效。Worker 初始每个 Run 并发 1，Provider 限流单独控制。队列有界且不可静默丢弃；容量和提高并发由部署配置及负载验证决定 |
| D09 | 停机和日历边界 | 默认跳过停机期间错过的调度时点并记录，不无限补跑；如业务需补一次 / 有界补跑可配置。增量下一次从已提交 checkpoint 继续，不因跳过调度直接推进边界。DST 不存在的本地时刻跳过，重复时刻每个逻辑计划仅执行一次；每月不存在的日期默认跳过该月，预览必须显示这些结果 |
| D10 | 错误边界 | 单条数据 / 映射错误记录失败，阻止依赖该记录的工作项，允许独立工作项继续；认证失效、结构不兼容、配置错误等系统性问题停止相关 Pipeline，依赖步骤不运行。全部终态如实统计，有失败 / 暂缓 / 未知结果不能报完全成功 |
| D11 | 自动重试 / 延迟引用 | 对可安全重试且已证明幂等的暂时性错误，默认最多 3 次总尝试，指数退避加抖动并遵守 Retry-After；可配置覆盖。未知远端写入先核对，不计为普通重试。延迟引用默认在前置阶段完成后最多 3 轮解析，无新增可用映射时提前结束并列为未解决；持久化依赖，恢复不重置计数 |
| D12 | 运行授权 / 窗口 | 保留已确认规则：配置整包一次确认，运行单独授权。仅打开编辑器、运行参数表单、Monitor 或日志直接通过 Host 工具完成，不附带保存 / 启动；合法自动触发在已批准范围内不重复等待聊天确认 |
| D13 | 数据写入 / 删除默认 | 新建 Pipeline 草稿建议使用保留源端删除结果（keep）和缺失引用 fail；写入模式、键及必填字段级策略必须在整包预览中显式列出。已配置的各 Pipeline / 主从策略优先，不以全局默认覆盖；不得由“采用建议”推导出允许删除生产数据 |
| D14 | 开发与交付 | 按 Phase 内部开发、模拟接口和隔离数据验证，再完成真实环境适配。正式首版仍必须通过四条路径、全模块能力和此前全部已确认要求；真实环境未验证部分必须单独标明，不能以缺资料为由永久删除验收项 |

D07～D11 是可配置的初始行为，不是 PLM 能力或容量保证。新增参数、默认值与最终实现应进入同一版本化 Schema、UI、知识包和测试矩阵；不得只写在 Agent Prompt 中。已有 Workflow 迁移先读取原语义，不能用新默认值静默改变原任务的错误继续、日程或并发规则。

### 22.2 剩余资料一次性收集

以下是外部事实和环境输入，不能由 AI 代答。后续按这四组集中提供 / 核查即可，不再拆成逐题 A/B/C；没有资料时先完成通用平台及模拟验证，具体 PLM 连接保持未验证 / 未启用状态。

| 资料组 | 一次提供的内容 | 用途 / 缺少时处理 |
|---|---|---|
| F01：PLM 数据与接口 | 已确认只有调用代码或样例；实施时取得其位置，提取清单查询、请求响应、稳定键、字段类型、Entity / 文件关联；PLM 厂商及版本等从资料中补齐 | 先提取契约再与已确认存在的两端测试环境比对；样例不完整处集中列出，不编造真实表名 / FieldId |
| F02：外部接口能力 | 已确认增量依赖可靠更新时间，写入 API 无幂等键及唯一业务键查重；待核实具体字段、分页、删除标记、创建 / 更新 / 上传、业务成功判定、限流及只读数据库能否核对 | 不再询问用户是否有幂等键；按第 23 节实现已知受限模式，其它能力从代码 / 样例和测试环境验证 |
| F03：部署与容量 | 已确认 Windows 后端、PLM SQL Server、API + Query 读取和两端独立测试环境；待核实 SQL Server 版本、主机 / runner、公司时区、APP 及目标连接、数量体积和实际频率 | 完成 Windows 适配和测试环境验证；首次全量目标按用户 8A 先压测再定，不推定配额或吞吐达标；连接信息通过现有配置系统录入 |
| F04：首批业务目标 | 用于首批验证的应用 / 目标模型、测试数据范围、需要启用的导入 / 导出 Workflow，以及明确偏离 D01～D14 的业务规则 | 若无例外，按默认方案设计；没有明确运行范围时只交付配置和模拟验证，不实际向第三方写入 |

不用为本设计在聊天中提供真实密钥、生产连接串或全量业务数据。已有资料可由实施工具从获授权的项目文档 / 配置中读取；能自行查明的事项由开发工具完成，不再重复要求用户填写。

### 22.3 给后续实施工具的推进规则

1. 不再因 Q8b、Q13、Q14、Q15 或普通实现命名反复等待用户选择；使用本节默认值并在交付中记录。
2. 先完成契约、全模块知识和工具覆盖、配置包、运行持久化与 UI 导航，再按完整验收矩阵推进；允许调查后调整物理表 / 服务组织，但保留外部行为和数据可靠性要求。
3. 一次性整理缺少的 F01～F04 资料，区分项目中可自行调查的内容和必须向业务方取得的信息；只问仍影响具体适配的缺项。
4. 若遇到必须改变已确认范围、真实接口不支持所需业务，或无法兼容的模型约束，用一份批量差异表说明问题、证据、建议和影响；不得默默降级，不为普通可逆实现选择追加审批流程。
5. 文档设计采用默认值，不等于本轮已获授权编程、部署、执行迁移或生产运行；本轮交付仍仅为开发文档。

## 23. 首批环境批量回答与设计落地

### 23.1 用户答案记录

用户回答：`1A 2A 3A 4A 5C 6B 7C 8A`。下表序号为本轮批量问题编号，与第 19 节的历史 Q 编号不同。所有环境信息为用户提供，尚未由本次文档任务连接环境实测。

| 批量题 | 用户答案 | 已确认条件 | 实施影响 |
|---|---|---|---|
| 1 | A | APP 后端部署 Windows | 首批以 Windows Scheduler 适配为实际部署验证目标；本轮不增加 Linux 生产验收要求，通用 Trigger 服务与适配器仍分离 |
| 2 | A | 首批 PLM 数据库为 SQL Server | 优先 SQL Server 元数据、参数化查询和数据类型适配；具体版本、表结构及连接待调查，不把答案扩大成所有目标库也已确认 |
| 3 | A | 允许 API 和直接数据库 Query 读取 | Query 发现清单及修改，API 逐产品 / Template / Tab 取明细；允许读取不等于已批准直接写 PLM 数据库 |
| 4 | A | APP、PLM 均有独立测试环境 | 四路径、引用、文件、Scheduler 和故障验证可在授权测试范围进行；生产运行仍不属于本轮文档授权 |
| 5 | C | 当前只有调用代码或样例 | 不假定有完整 OpenAPI / 接口文档；从代码 / 样例提取事实，建立契约夹具，与测试环境逐项验证并记录资料缺口 |
| 6 | B | 以可靠更新时间识别新增 / 修改 | 首批使用时间高水位 + 稳定键 + 重叠窗口；核查子表 / Tab / 文件更新时间覆盖，不能推定有删除流水 |
| 7 | C | PLM 写入 API 无幂等键，亦无唯一业务键查询查重 | 非幂等写入不自动重试；本地导出账本防重复调度，远端未知结果隔离，提供证据核对 / 人工解决路径，不承诺 exactly-once |
| 8 | A | 首次全量时限先压测再确定 | 本文不写死 8 / 24 小时承诺；报告规模、吞吐、瓶颈后确定可验收的目标 |

### 23.2 首批 PLM 无幂等写入能力的完整处理

这是需要实现的可靠性模式，不是删除 API 导出需求，也不是以风险提示替代功能。

1. **配置期明确能力：** Provider Operation 标记实际副作用、是否有已知目标 ID、是否可证明幂等、允许核对的来源。首批创建类操作默认 `non_idempotent`，不得由模型或 HTTP 方法名推断可重试。更新 / 删除也须按实际语义验证，不能仅凭 PUT / DELETE 名字放开。
2. **操作账本：** 以稳定的本地导出操作键关联源记录 / 业务版本、目标系统、Operation、Payload 摘要和配置快照，保存请求尝试、派发状态、结果和远端 ID。对同一操作建立唯一性及领取保护，重复工具调用、页面点击、计划投递和 Worker 接管返回同一操作。新业务版本的合法再次导出不被误当重复。
3. **发送与恢复：** 发送前持久化尝试；只有已验证成功响应 / 状态证据才能登记成功。超时、连接中断、响应解析失败或发送后状态提交前崩溃，都可能已经产生远端效果；无法证明未发送 / 未应用时进入 `UnknownOutcome`。普通 4xx / 5xx 也按第三方实际事务语义判断，不默认失败响应必然没有写入。
4. **有界自动核对：** 可以调查现有 SQL Server 只读 Query、已知远端 ID、第三方执行日志或返回关联信息是否可唯一证明结果。使用数据库核对必须验证记录可见性、权限、唯一性、异步提交及一致性；“没有查到一条记录”在缺少完整性保证时不能证明从未执行。不能擅自向 PLM 业务表加列 / 加唯一约束来伪造连接器幂等能力。
5. **人工证据解决：** 提供可打开的未知操作列表和详情，展示脱敏 Payload、源对象、时间、尝试和可用证据。受权人员可按实际证据确认成功并关联真实远端 ID、确认未应用并允许重新发送，或继续保留未知；工具必须记录实际操作及证据，Agent 不得凭自然语言推测代替确认。发现重复远端记录时登记冲突，不任意选一条覆盖映射。
6. **与恢复和增量一致：** 未知项不随服务重启、租约过期、失败项重试或全量重跑自动重发；后续同一目标的依赖操作按策略等待。未知结果阻止相关增量进度按默认规则提交，独立 Pipeline 可继续；Run 总体不得显示完全成功。
7. **结果能力边界：** 本地账本防止可控的重复派发，但不能在远端缺少幂等 / 可靠核对能力时消除发送与提交之间的不确定性。正式验收应证明系统保留并能解决这类状态，不要求虚构自动核对，也不接受以停止全部 API 导出作为实现结果。

`workflow_change_run` 的 `resolve_unknown`、运行 UI 和日志使用同一确定性服务；证据结论、远端 ID、操作者及版本进入审计。已有授权的处理不再增加包内重复确认；任何改变实际业务范围的新运行仍遵守原运行授权契约。

### 23.3 首批 SQL Server 时间增量的实施细节

- 发现并记录真实更新时间字段、稳定唯一键（可为复合键）、精度、时区和索引；按 `(modifiedAt, stableKey)` 作确定性排序与键集分页，不使用只按时间的翻页或不稳定 offset 作为唯一恢复依据。
- 从来源时间语义建立固定窗口，使用有类型的参数传值；可配置重叠回读及按源键 / 版本去重。重叠长度应结合提交延迟、精度和压测结果确定，不从开发机器时间或任意固定分钟数推导无遗漏保证。
- 明确如何应对长事务迟提交和读取一致性，禁止依赖脏读来追求速度。若实际更新时间机制无法覆盖测试中的迟提交，需要源端机制、可证明覆盖的回溯策略或显式对账补偿，不能仅因用户选择“可靠更新时间”就跳过工程验证。
- 主表时间不覆盖子表 / Tab / Entity / 文件变化时，分别查询各自流，或根据经验证的父级传播机制重取相关产品数据；用统一工作项键去重，不重复创建映射。
- 时间增量不包含已硬删除记录；删除需可靠 tombstone / 删除标记或完整范围对账。没有证据时沿用默认 keep。
- 测试应覆盖同时间多记录跨页、更新发生于扫描过程中、迟提交、相同产品多个 Tab 修改、空 Tab、部分失败后恢复和基线切换；只有目标提交及引用解决满足策略后提交 checkpoint。

### 23.4 用现有调用代码 / 样例建立可维护契约

先定位用户已有调用代码和样例，不假定它们位于某个尚未发现的目录。提取 Provider、认证引用方式、URL / 参数、HTTP 方法、Payload、响应节点、业务错误、分页和远端 ID，形成版本化接口能力清单。样例中没有出现的字段不能据此认定永远缺失，单个成功请求也不能证明所有错误 / 分页行为。

将脱敏样例固化为契约测试和模拟器夹具，再在已授权的 PLM 测试环境核对。明确标记 `user_provided / sample_derived / test_verified / unknown` 的事实来源。Agent 获取这些能力而不是自行补造 OpenAPI。认证、生产 URL 与密钥由既有注册机制管理，不复制进知识文件或测试夹具。

### 23.5 压测后确定首次全量目标

在两端测试环境用有代表性的 Template、Tab、主从数组、引用和真实文件大小，逐步增加工作项及并发。报告实际产品数、工作项数、API 次数、传输体积、限流 / 重试比例、每秒成功工作项、各阶段耗时、数据库 / 文件 / 网络瓶颈及资源使用。

先验证默认串行模式，再在不违反 PLM 配额与写入互斥的前提下试验有界并发。给出首次全量与日常增量分别的容量估算、测量条件和余量；生产规模不同的外推明确列出假设。以报告确定目标完成窗口和配置，不把模拟器速度或外推估算当成已完成的真实全量性能验收。

### v0.24 明确未做（及原因）

- 数据集成 Phase 2–4（外部系统凭据 / 映射 / ID 映射表 / 管道运行）：依赖 §19 尚未确认的外部事实，且需要新表与后台运行时，无法在不知道对方系统的情况下验证。
- Scheduler、菜单发布、运行 / 监控 / 日志工具：涉及运行时副作用与新的存储 / 工作进程，需单独设计与测试。
- 类型 49/50/205/44/45 的详细配置：已由 `workflow_config_one_task` 覆盖（v0.25）；消息 60-63、53、74 等类型以命令服务自身的警告为准，尚未逐一实测。
