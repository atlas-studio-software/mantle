#!/usr/bin/env bash
set +e
echo "@@cloudtest-begin@@"
bash .cloudtest-job/command.sh
code=$?
echo "@@cloudtest-exit=${code}@@"
exit $code
