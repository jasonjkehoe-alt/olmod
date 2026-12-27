@echo off
setlocal EnableDelayedExpansion
set "MSBUILD=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set "LOG=C:\dec26-shootdoors-staged\build-dec26-shootdoors.log"
set "OVERLOAD=C:\Program Files (x86)\Steam\steamapps\common\Overload"
if not exist C:\dec26-shootdoors-staged mkdir C:\dec26-shootdoors-staged
cd /d C:\dec26-shootdoors-olmod-wt\GameMod
"%MSBUILD%" GameMod.csproj /t:Restore /p:OverloadDir="%OVERLOAD%" > "%LOG%" 2>&1
echo RESTORE_EXIT=!ERRORLEVEL! >> "%LOG%"
"%MSBUILD%" GameMod.csproj /t:Rebuild /p:Configuration=Release /p:OverloadDir="%OVERLOAD%" >> "%LOG%" 2>&1
echo REBUILD_EXIT=!ERRORLEVEL! >> "%LOG%"
findstr /c:"RESTORE_EXIT" /c:"REBUILD_EXIT" /c:"error" "%LOG%"
endlocal
