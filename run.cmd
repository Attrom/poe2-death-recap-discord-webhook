@echo off
rem Starts Death Recap Poster. Extra arguments are passed on, e.g. run.cmd --test-webhook
cd /d "%~dp0"
set "PY="
py -3 -c "import sys; sys.exit(sys.version_info < (3, 10))" >nul 2>&1 && set "PY=py -3"
if not defined PY (
  python -c "import sys; sys.exit(sys.version_info < (3, 10))" >nul 2>&1 && set "PY=python"
)
if not defined PY (
  echo Death Recap Poster needs Python 3.10 or newer.
  echo Get it from https://www.python.org/downloads/ and tick "Add python.exe to PATH"
  echo during the install, then run this again.
  pause
  exit /b 1
)
%PY% death_recap_poster.py %*
pause
