@echo off
setlocal EnableDelayedExpansion
set "MSBUILD=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set "LOG=D:\dec22-napalm-selfhurt-olmod-wt\tools\build-dec22-napalm-selfhurt.log"
set "OVERLOAD=C:\Program Files (x86)\Steam\steamapps\common\Overload"
cd /d D:\dec22-napalm-selfhurt-olmod-wt\GameMod
"%MSBUILD%" GameMod.csproj /t:Restore /p:OverloadDir="%OVERLOAD%" > "%LOG%" 2>&1
echo RESTORE_EXIT=!ERRORLEVEL! >> "%LOG%"
"%MSBUILD%" GameMod.csproj /t:Rebuild /p:Configuration=Release /p:OverloadDir="%OVERLOAD%" >> "%LOG%" 2>&1
echo REBUILD_EXIT=!ERRORLEVEL! >> "%LOG%"
findstr /c:"RESTORE_EXIT" /c:"REBUILD_EXIT" /c:"error" "%LOG%"
endlocal
