@echo off
setlocal
echo === GameHelper2 Self-Healing Offset Patcher (zword -AutoFix -Rebuild) ===
pwsh -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\zword-offset-doctor.ps1" -AutoFix -Rebuild
set "RC=%ERRORLEVEL%"
echo.
if "%RC%"=="0" (
    echo [OK] Offsets verificados/curados e build concluido.
) else (
    echo [ERRO] Codigo de saida: %RC%
)
pause
exit /b %RC%
