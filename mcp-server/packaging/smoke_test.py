# CI smoke test for the frozen server: python smoke_test.py <path to kh-elec-mcp(.exe)>
import asyncio, sys
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client
async def main():
    async with stdio_client(StdioServerParameters(command=sys.argv[1], args=[])) as (r, w):
        async with ClientSession(r, w) as s:
            info = await s.initialize()
            tools = await s.list_tools()
            res = await s.call_tool("search_cables", {"query": "4x16"})
            print(info.server_info.name, len(tools.tools), "tools;", str(res.content[0].text)[:150])
            assert not res.is_error
asyncio.run(main())
