@echo off
call "%~dp0Install.cmd" --uninstall "%~1"
exit /b %errorlevel%
