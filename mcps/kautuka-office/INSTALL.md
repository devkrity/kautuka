# Install Kautuka Office

Use the Kautuka Manager and Gateway build with Skills over MCP. Build from this directory with Node, npm, Python 3.14 and uv.

```sh
npm ci --ignore-scripts
uv sync --locked
uv run --locked pytest
python -I build_mcpb.py
```

Import the resulting archive under Connectors. Review approval settings before enabling it. Test connection should report one tool, `office_run_code`. Confirm the agent can load docx, pptx, xlsx and pdf. Choose the existing file grant for each agent. Creating persistent files requires Can edit. Agent shell access is unnecessary.

Check document generation with synthetic files before using important data. The runner can change any writable file in its mount. Keep backups of files and the previous package when upgrading.
