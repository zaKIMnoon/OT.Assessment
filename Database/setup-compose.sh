#!/bin/bash
set -eu

if [ -x /opt/mssql-tools18/bin/sqlcmd ]; then
    sqlcmd=/opt/mssql-tools18/bin/sqlcmd
elif [ -x /opt/mssql-tools/bin/sqlcmd ]; then
    sqlcmd=/opt/mssql-tools/bin/sqlcmd
else
    echo "sqlcmd is not available in the SQL Server image." >&2
    exit 1
fi

for attempt in $(seq 1 60); do
    if "$sqlcmd" -S sqlserver -U sa -C -l 3 -t 5 -b -Q "SELECT 1" >/dev/null 2>&1; then
        exec "$sqlcmd" -S sqlserver -U sa -C -b -i DatabaseGenerate.sql
    fi
    sleep 2
done

echo "SQL Server did not become ready; database setup was not applied." >&2
exit 1
