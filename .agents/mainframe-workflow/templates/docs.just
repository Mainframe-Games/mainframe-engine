
# Serve the docs site (docs-site/, renders docs/) with live reload and open it
docs: _docs-deps
    npm --prefix docs-site run dev -- --open

# Build the docs site into docs-site/dist; fails on a broken link or a page that does not render
docs-build: _docs-deps
    npm --prefix docs-site run build

# Install the docs-site packages when node_modules is missing or older than package-lock.json
_docs-deps:
    #!/usr/bin/env bash
    set -euo pipefail
    if [ ! -f docs-site/package-lock.json ]; then
        npm --prefix docs-site install --no-audit --no-fund
    elif [ ! -f docs-site/node_modules/.package-lock.json ] || [ docs-site/package-lock.json -nt docs-site/node_modules/.package-lock.json ]; then
        npm --prefix docs-site ci --no-audit --no-fund
    fi
