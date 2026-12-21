# Install Kautuka Office

Use Python 3.14 and uv to build the connector.

```sh
uv sync --locked
uv run --locked pytest
python -I build_mcpb.py
```

Follow the [container build](image/README.md) and register the prepackaged image by digest in Connectors. The command is /opt/kautuka/mcpb/.venv/bin/python with arguments -m and kautuka_office.server. Update the command when replacing the former code runner. Keep the connector ID and existing file grant. Review per-function approvals because the tool names changed.

Test connection should discover ten functions and eight MCP skills. No access leaves Agent Files unavailable. Read access supports inspection and previews. Can edit permits saving new working files. Chat uploads stay read-only. The agent shell can remain disabled.

Try a new chat. Request a file, then change one detail and request the revision. Download both from chat and confirm the original is intact.
