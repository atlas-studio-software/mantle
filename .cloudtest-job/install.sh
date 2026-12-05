#!/usr/bin/env bash
set -euo pipefail
echo "cloudtest: npm ci"
npm ci --no-audit --no-fund
