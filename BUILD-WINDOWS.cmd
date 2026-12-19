@echo off
setlocal
cd /d "%~dp0"
pushd web || exit /b 1
call npm ci || goto failed
call npm run build || goto failed
popd
dotnet publish server\GoldSettle.csproj -c Release -o app || exit /b 1
xcopy web\dist\* app\wwwroot\ /E /I /Y >nul || exit /b 1
echo Build complete. Run START-WINDOWS.cmd
exit /b 0
:failed
popd
exit /b 1
