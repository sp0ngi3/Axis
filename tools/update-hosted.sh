#!/bin/sh
set -eu
cd /opt/axis
dc() { docker compose --env-file /etc/axis/hosted.env -f docker-compose.hosted.yml "$@"; }

test "$(git branch --show-current)" = main || { echo "Expected main" >&2; exit 1; }
git diff --quiet && git diff --cached --quiet || { echo "Local changes detected" >&2; exit 1; }
test -s /srv/axis/data/axis.db || { echo "Existing database missing" >&2; exit 1; }
dc config --quiet
backup=$(mktemp --suffix=.partial /srv/axis/backups/axis-before-update-XXXXXXXX)
dc exec -T axis-web wget -qO- http://127.0.0.1/api/backup/export > "$backup"
python3 - "$backup" <<'PY'
import json, shutil, sqlite3, sys, tempfile, zipfile
from contextlib import closing
from pathlib import Path

with zipfile.ZipFile(sys.argv[1]) as archive, tempfile.TemporaryDirectory() as tmp:
    json.loads(archive.read("manifest.json"))
    path = Path(tmp) / "axis.db"
    with archive.open("axis.db") as src, path.open("wb") as dst:
        shutil.copyfileobj(src, dst)
    with closing(sqlite3.connect(path.as_uri() + "?mode=ro", uri=True)) as db:
        db.execute('SELECT 1 FROM "Goals" LIMIT 1')
        if db.execute("PRAGMA integrity_check").fetchall() != [("ok",)]:
            sys.exit("Backup integrity check failed")
PY
mv -- "$backup" "${backup%.partial}.zip"
echo "Verified backup: ${backup%.partial}.zip"

git pull --ff-only origin main
dc up -d --build --wait axis-api axis-web
dc up -d axis-tunnel
dc ps
