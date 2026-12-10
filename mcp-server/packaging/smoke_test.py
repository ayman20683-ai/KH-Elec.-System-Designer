# CI smoke test for the frozen server: python smoke_test.py <path to kh-elec-mcp(.exe)>
# Starts it over stdio like an AI app does, lists the tools and runs one calculation; then the light profile.
import asyncio
import sys

from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client


async def session(exe: str, args: list[str]) -> int:
    async with stdio_client(StdioServerParameters(command=exe, args=args)) as (r, w):
        async with ClientSession(r, w) as s:
            info = await s.initialize()
            tools = await s.list_tools()
            res = await s.call_tool("search_cables", {"query": "4C-95"})
            assert not res.is_error, res.content
            print(info.server_info.name, info.server_info.version, args or "full", len(tools.tools), "tools")
            return len(tools.tools)


async def main() -> None:
    exe = sys.argv[1]
    full = await session(exe, [])
    light = await session(exe, ["--tools", "light"])
    assert 15 <= light < full, (light, full)


asyncio.run(main())
