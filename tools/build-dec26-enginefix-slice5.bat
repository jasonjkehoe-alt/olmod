@echo off
setlocal EnableDelayedExpansion
set "MSBUILD=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set "LOG=D:\dec26-enginefix5-staged\build-dec26-enginefix-slice5.log"
set "OVERLOAD=C:\Program Files (x86)\Steam\steamapps\common\Overload"
if not exist D:\dec26-enginefix5-staged mkdir D:\dec26-enginefix5-staged
cd /d D:\dec26-enginefix5-olmod-wt\GameMod
"%MSBUILD%" GameMod.csproj /t:Restore /p:OverloadDir="%OVERLOAD%" > "%LOG%" 2>&1
echo RESTORE_EXIT=!ERRORLEVEL! >> "%LOG%"
"%MSBUILD%" GameMod.csproj /t:Rebuild /p:Configuration=Release /p:OverloadDir="%OVERLOAD%" >> "%LOG%" 2>&1
echo REBUILD_EXIT=!ERRORLEVEL! >> "%LOG%"
findstr /c:"RESTORE_EXIT" /c:"REBUILD_EXIT" /c:"error" "%LOG%"
endlocal
