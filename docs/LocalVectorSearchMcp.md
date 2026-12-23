# LocalVectorSearch integration

## Built-in Knowledge Store search

OllamaChat uses DimonSmart.LocalVectorSearch 0.1.8 directly, without starting an MCP server. Each Knowledge Store indexes only its retained canonical Markdown. Existing sources and store metadata are retained; the legacy derived vector database is not used or migrated. Rebuild any old store with the new backend.

New stores default to built-in E5-small on CPU; select the heavier BGE-M3 model or Ollama with an explicit embedding model if desired. Set the default for new stores under Application Settings → Retrieval. Embedded models are selected from the package’s pinned catalog (multilingual-e5-small and bge-m3); Ollama model names can be selected from discovery or entered manually. For multilingual documents, start with [bge-m3:latest](https://ollama.com/library/bge-m3); [qwen3-embedding:0.6b](https://ollama.com/library/qwen3-embedding) and [nomic-embed-text:latest](https://ollama.com/library/nomic-embed-text) are alternatives. Install the model on the chosen Ollama server before indexing. Default similarity thresholds are 0.78 for E5, 0.60 for embedded BGE-M3 and 0.70 for Ollama; configure them under Retrieval or override them with a RAG Provider Profile. Only the selected model assets are downloaded lazily and reused across stores. For an offline installation, configure the application:

```json
{
  "KnowledgeEmbeddings": {
    "AllowModelDownload": false,
    "ModelDirectories": {
      "multilingual-e5-small": "D:/Models/e5",
      "bge-m3": "D:/Models/bge"
    }
  }
}
```

Each directory must contain the model-specific pinned ONNX file and sentencepiece.bpe.model described in the [library documentation](https://github.com/DimonSmart/LocalVectorSearchMcp/blob/main/docs/configuration.md#embedded-semantic-search-without-ollama). This does not affect chat model selection.

## Optional Markdown MCP server

[LocalVectorSearchMcp](https://github.com/DimonSmart/LocalVectorSearchMcp) provides structural Markdown reading, navigation, search and editing. OllamaChat does not install or start it unless explicitly configured as an external MCP server.

## Read-only, without embeddings

Install the tool separately if desired:

```sh
dotnet tool install --global DimonSmart.LocalVectorSearchMcp
```

In **MCP Servers → Add Server**, choose **Local Command**. Set a name such as LocalVectorSearchMcp, Command to the installed executable (use its absolute path if not on the application's PATH), and Arguments (one per line) to:

```text
--project-root
/absolute/path/to/project
--embedding-provider
none
--search-mode
lexical
```

Leave **Pass OllamaChat session binding argument** off (the default for new servers). Configure access using the external server arguments or YAML, not per-binding Roots or overrides. Use an existing absolute project directory. OllamaChat runs MCP child processes from its executable directory; do not rely on their current directory to select the project. Optionally add `--root` and a relative document directory to narrow access. For the initial lexical index, run the same command with `--reindex` separately, or invoke the server's reindex tool. Select only the required tools in the agent's MCP bindings.

## Editing (explicit opt-in)

Create a YAML file at an absolute path, for example `/absolute/path/to/project/local-vector-search-mcp.yml`:

```yaml
knowledgeBase:
  root: docs
  allowWrites: true
```

Ensure the selected docs directory exists. Add two lines to Arguments: `--config` and the absolute YAML path. This grants the external server write access within that configured root; enable it only for projects and agents that require editing. Use explicit tool selection rather than granting all tools. Read-only access is the default without this opt-in.

Use `kb_list_files`, `kb_outline`, `kb_read` (continue with its returned next pointer), `kb_search`, `kb_patch` and `kb_edit_table`. See the upstream [configuration guide](https://github.com/DimonSmart/LocalVectorSearchMcp/blob/main/docs/configuration.md) and tool contracts for details.

Old Built-in Markdown Document bindings are unavailable after removal. Remove them manually and configure new external bindings with explicitly chosen tools and access. No legacy binding, file path, or permission is automatically transferred.
