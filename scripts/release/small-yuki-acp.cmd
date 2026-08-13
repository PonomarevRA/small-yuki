@echo off
setlocal
set "PACKAGE_ROOT=%~dp0"
if not defined SMALL_YUKI_HOME set "SMALL_YUKI_HOME=%LOCALAPPDATA%\small-yuki"
if not defined SMALL_YUKI_DATA_PATH set "SMALL_YUKI_DATA_PATH=%SMALL_YUKI_HOME%\lancedb"
if not defined SMALL_YUKI_MCP_CONFIG_PATH set "SMALL_YUKI_MCP_CONFIG_PATH=%SMALL_YUKI_HOME%\mcp-servers.json"
if not defined SMALL_YUKI_WORKSPACE_ROOT set "SMALL_YUKI_WORKSPACE_ROOT=%USERPROFILE%\Documents"
"%PACKAGE_ROOT%acp\SmallYuki.Acp.exe" %*
exit /b %ERRORLEVEL%
