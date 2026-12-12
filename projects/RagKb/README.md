# RagKb

**把 Markdown 文档切分、向量化、存进 PostgreSQL，然后用自然语言提问，拿到基于原文的回答。**

全链路跑在本地：Ollama 做嵌入和生成，pgvector 做向量检索，不依赖任何云服务。附带一套 20 条的评测集，每次改动都能跑出可对比的分数。

---

## 效果

在 [pgvector 官方 README](https://github.com/pgvector/pgvector)（42,221 字符）上，切成 145 段，20 条评测题的实测结果：

| 指标 | 值 | 含义 |
|---|---|---|
| **recall@3** | **75.0%** | top-3 里能找到答案的比例 |
| **recall@5** | **85.0%** | top-5 里能找到答案的比例 |
| **MRR** | **0.647** | 命中时平均排在第 1.5 名左右 |

端到端耗时：切分 < 10ms，嵌入 145 段约 2.4 秒，检索 30ms，生成约 10 秒（本地 qwen3:8b）。

## 它解决什么问题

大模型的上下文装不下整份文档。RAG 的做法是：**先把文档切成小段，把每段变成向量存起来；提问时找出最相关的几段，连同问题一起喂给模型。**

听起来简单，但实际做下来，三个环节都会出错：

```
切分错  → 一段里混了两个主题，向量语义模糊，检索排不对
检索错  → 相关段落在库里，但没排进 top-K
生成错  → 找到了正确的段，模型却没照着答
```

这个项目把三段分开做，**每一段都有独立的验收方式**——尤其是检索层，用 20 条评测集把「准不准」变成可量化的分数。

## 数据流

```
Markdown 文件
    │
    ├─ 1. 切分（Ingestion/TextSplitter）
    │     代码块保护 → 按标题断开 → 累积到 500 字符 → 段落级重叠
    │
    ├─ 2. 嵌入（Embedding/EmbeddingClient）
    │     bge-m3，1024 维，批量 32 条一次请求
    │
    ├─ 3. 存储（Storage/PgVectorStore）
    │     PostgreSQL + pgvector，表 chunks(doc_id, chunk_index, content, section, embedding)
    │
    ├─ 4. 检索（Storage/PgVectorStore.SearchAsync）
    │     余弦距离排序 + 章节降权（Reference/FAQ 加 0.05 惩罚）
    │
    └─ 5. 生成（Rag/PromptBuilder + OllamaChatClient）
          拼「资料 + 问题」→ qwen3:8b → 带引用来源的回答
```

## 快速开始

### 前置条件

| 依赖 | 版本 | 说明 |
|---|---|---|
| .NET SDK | 10.0+ | |
| PostgreSQL | 17 | 需要安装 [pgvector](https://github.com/pgvector/pgvector) 扩展 |
| Ollama | 最新 | 需要 `bge-m3`（嵌入）和 `qwen3:8b`（生成） |

```bash
ollama pull bge-m3
ollama pull qwen3:8b
```

### 建库

```bash
psql -U postgres -c "CREATE DATABASE ragkb;"
psql -U postgres -d ragkb -c "CREATE EXTENSION vector;"
```

### 配置

`appsettings.json` 已经包含所有默认值（切分参数、模型地址、降权配置），**不需要改**。

只需新建 `appsettings.Development.json`，放连接串：

```json
{
  "ConnectionStrings": {
    "RagKb": "Host=localhost;Port=5432;Database=ragkb;Username=postgres;Password=你的密码"
  }
}
```

这个文件已在 `.gitignore` 中，不会进仓库；`appsettings.json` 里也没有任何密钥，所以可以放心提交。

### 跑

```bash
# 完整流程：切分 → 嵌入 → 入库 → 检索 → 生成
dotnet run

# 只跑评测（读已有数据，不重新切分）
dotnet run -- eval
```

---

## 评测

### 评测集

`eval/questions.json` 里 20 条，每条三个字段：

```json
{
  "id": 4,
  "question": "What is the default value of the m parameter for HNSW?",
  "answerKeywords": ["16 by default"],
  "expectedChunks": [21],
  "verified": true
}
```

**`expectedChunks` 必须人工核对**——先想问题，再去文档里找答案在第几段。

> 这里踩过一个坑：一开始直接把检索返回的 top-3 抄进 `expectedChunks`，跑出 20/20、MRR 1.000。**那是自己给自己打分。** 真实基线是 60%。

### 指标

```
recall@k  = top-k 里有任何一段命中就算对
MRR       = 命中排名倒数的平均值（第 1 名 1.0，第 2 名 0.5，第 3 名 0.33）
```

**两个 recall 的差值比单个数字有用**：

| recall@3 | recall@5 | 说明 |
|---|---|---|
| 65% | 85% | 答案招回来了但排不上来 → 做 rerank |
| 65% | 68% | 压根没招回来 → 做查询改写 |

## 三个关键设计决策

### 1. 切分按标题断开，最多 500 字符

普通做法是按字符数硬切，或者按段落累积到上限。这会切出「前半段讲半精度向量、后半段讲二进制向量」的混合段落——向量被两个主题拉向中间，检索时离谁都不近。

改成**遇到 `##` / `###` 标题强制断开，且章节边界不做重叠**：

| | 改之前 | 改之后 |
|---|---|---|
| 段数 | 110 | 145 |
| 跨章节段 | 26（24%） | **0** |
| recall@3 | 60% | 65% |
| MRR | 0.400 | **0.620** |

**注意 MRR 涨了 44%，recall 只涨 5 个百分点**——切分改善的是「命中的排第几名」，不是「能不能招回来」。

### 2. 代码块用占位符保护

Markdown 里代码块内部有空行。如果直接按 `\n\n` 拆分，代码块会被切成两半。

做法是把每个代码块换成一个 5 字符的占位符，切完再还原。

**但判断长度必须用占位符背后的真实长度**——否则一个 400 字符的代码块只按 5 字符计算，累积逻辑会以为"还能塞"，最终单段膨胀好几倍。

验证方法：pgvector README 里 121 个代码块，切完检查每段的 ` ``` ` 数量是否为偶数。

### 3. 章节降权：给术语表加惩罚

`## Reference` 和 `## Frequently Asked Questions` 是术语表式写法，把每个概念都定义了一遍——**在向量空间里"离谁都近"**，于是抢走所有问题的 top-K。

做法：检索后对这两章的段加 0.05 的距离惩罚。

调参实验（同一套评测集）：

| 惩罚 | recall@3 | recall@5 | MRR |
|---|---|---|---|
| 0 | 65.0% | 85.0% | 0.620 |
| 0.03 | 65.0% | 85.0% | 0.625 |
| **0.05** | **75.0%** | 85.0% | **0.647** |
| 0.08 | 75.0% | **80.0%** | 0.637 |

**0.03 太轻**（没有效果），**0.08 太重**（答案本来就在 FAQ 里的题被挤出 top-5，recall@5 反而掉了）。

两个方向的失败方式完全不同，只有都试过才知道最优值在中间。

## 目录结构

```
RagKb/
├── Program.cs                    入口：五步流程 + eval 模式
├── Ingestion/
│   └── TextSplitter.cs           切分：代码块保护、标题断开、段落重叠
├── Embedding/
│   └── EmbeddingClient.cs        bge-m3 嵌入，支持批量
├── Storage/
│   └── PgVectorStore.cs          建表、写入、检索 + 章节降权
├── Rag/
│   ├── PromptBuilder.cs          拼「资料 + 问题」
│   └── OllamaChatClient.cs       qwen3 生成（think:false 关思考）
├── eval/
│   ├── questions.json            20 条评测集
│   └── EvalRunner.cs             recall@3/@5 + MRR
├── appsettings.json              配置模板（无密钥）
└── appsettings.Development.json  本机密码（gitignore）
```

约 980 行 C#，没有第三方 RAG 框架——`Microsoft.Extensions.AI` 之外只有 `Pgvector` 和 `Configuration.Json` 两个包。

## 已知限制

| 限制 | 说明 |
|---|---|
| 只支持 Markdown | PDF / Word / HTML 需要额外的解析层 |
| 单文档评测 | 20 条题全针对一份 README，跨文档检索会暴露新问题 |
| 评测集只有 20 条 | 单条误差就占 5 个百分点 |
| 降权是"一刀切" | 章节级惩罚，不区分具体段落；答案真在 FAQ 里的题会被误伤 |
| 没有真正的 rerank 模型 | 现在是规则降权（距离 + 常数），不是 cross-encoder |
| 生成要 10 秒 | 大头是 prefill（读 1500 token 资料约 7.8 秒），不是生成 |
| 没有单测 | `TextSplitter` 和 `EvalRunner` 靠跑一遍肉眼验 |

## 下一步

- [ ] 查询改写：把口语问法转成文档用词（剩下 3 条未命中的主因）
- [ ] 多文档支持 + 跨文档评测集
- [ ] `TextSplitter` 单测（切分逻辑改一次就要验一遍，应该自动化）
- [ ] prefill 优化：topK 3 → 2，或换更快的模型
