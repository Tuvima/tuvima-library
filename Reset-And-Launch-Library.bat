@echo off
:: Keep configuration and keys. A new database requires explicit confirmation.
call "%~dp0tools\Launch-Library.bat" Fresh
exit /b %errorlevel%
