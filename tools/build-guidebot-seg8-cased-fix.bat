@echo off
setlocal EnableDelayedExpansion
set MSBUILD="C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
set LOG=C:\Users\admin\olmod\tools\build-guidebot-seg8-cased-fix.log
cd /d C:\Users\admin\olmod\GameMod
%MSBUILD% GameMod.csproj /t:Restore > "%LOG%" 2>&1
echo RESTORE_EXIT=!ERRORLEVEL! >> "%LOG%"
%MSBUILD% GameMod.csproj /t:Rebuild /p:Configuration=Release >> "%LOG%" 2>&1
echo REBUILD_EXIT=!ERRORLEVEL! >> "%LOG%"
endlocal
