"""Chat with the KH Elec. MCP server from ANY OpenAI-compatible model.

Works with local and cloud models that speak the OpenAI Chat Completions
API with tool calling, for example:

  Ollama (local)  MODEL_BASE_URL=http://localhost:11434/v1  MODEL_NAME=qwen3:8b       MODEL_API_KEY=ollama
  OpenAI          MODEL_BASE_URL=https://api.openai.com/v1  MODEL_NAME=<model>        MODEL_API_KEY=sk-...
  Gemini          MODEL_BASE_URL=https://generativelanguage.googleapis.com/v1beta/openai/  MODEL_NAME=<model>
  DeepSeek        MODEL_BASE_URL=https://api.deepseek.com/v1  MODEL_NAME=deepseek-chat
  OpenRouter      MODEL_BASE_URL=https://openrouter.ai/api/v1 MODEL_NAME=<provider/model>

Run:  pip install -e ".[examples]"  then  python examples/any_model_chat.py
"""

from __future__ import annotations

import json
import os
import sys

import anyio
from mcp import Client, StdioServerParameters
from openai import AsyncOpenAI


def to_openai_tools(mcp_tools) -> list[dict]:
    return [
        {
            "type": "function",
            "function": {
                "name": t.name,
                "description": t.description or "",
                "parameters": t.input_schema,
            },
        }
        for t in mcp_tools
    ]


async def main() -> None:
    llm = AsyncOpenAI(
        base_url=os.environ.get("MODEL_BASE_URL", "http://localhost:11434/v1"),
        api_key=os.environ.get("MODEL_API_KEY", "ollama"),
    )
    model = os.environ.get("MODEL_NAME", "qwen3:8b")
    # Small local models choose tools better from a short list: "light" by default here (KH_ELEC_TOOLS=full for all).
    tools = os.environ.get("KH_ELEC_TOOLS", "light")
    server = StdioServerParameters(command=sys.executable, args=["-m", "kh_elec_mcp.server", "--tools", tools])

    async with Client(server) as mcp:
        tools = to_openai_tools((await mcp.list_tools()).tools)
        messages: list[dict] = [{"role": "system", "content": mcp.instructions or ""}]
        print(f"Connected: {len(tools)} tools, model={model}. Type 'exit' to quit.")

        while True:
            user = input("\nYou: ").strip()
            if user.lower() in {"exit", "quit"}:
                break
            messages.append({"role": "user", "content": user})

            for _ in range(10):  # tool-call rounds per question
                resp = await llm.chat.completions.create(model=model, messages=messages, tools=tools)
                msg = resp.choices[0].message
                messages.append(msg.model_dump(exclude_none=True))
                if not msg.tool_calls:
                    print(f"\nAI: {msg.content}")
                    break
                for call in msg.tool_calls:
                    args = json.loads(call.function.arguments or "{}")
                    print(f"  -> {call.function.name}({args})")
                    result = await mcp.call_tool(call.function.name, args)
                    text = (
                        json.dumps(result.structured_content, ensure_ascii=False)
                        if result.structured_content is not None
                        else "\n".join(getattr(c, "text", "") for c in result.content)
                    )
                    messages.append({"role": "tool", "tool_call_id": call.id, "content": text})


if __name__ == "__main__":
    anyio.run(main)
