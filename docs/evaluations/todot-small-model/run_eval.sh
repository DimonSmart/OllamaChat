#!/usr/bin/env bash
# Run one synthetic native evaluation in an isolated worktree. Assumes the model and SDK are already installed.
set -euo pipefail
cd "$(dirname "$0")"
run=$1
checkout=$2
case "$3" in
 q3) model='qwen3-1.7b-q8'; gguf='model/Qwen3-1.7B-Q8_0.gguf'; template=(--chat-template-kwargs '{"enable_thinking":false}');;
 q25) model='qwen2.5-1.5b-q8'; gguf='model/qwen2.5-1.5b-instruct-q8_0.gguf'; template=();;
 *) echo 'Unknown model; expected q3 or q25' >&2; exit 2;;
esac
[ ! -e "$run.jsonl" ] || { echo 'Run ID already exists; choose a fresh name' >&2; exit 2; }
export PATH="$PWD/sdk:$PATH" DOTNET_ROOT="$PWD/sdk" DOTNET_CLI_HOME="$PWD/dotnet-home" NUGET_PACKAGES="$PWD/nuget" DOTNET_NOLOGO=1 DOTNET_CLI_TELEMETRY_OPTOUT=1 NO_PROXY='127.0.0.1,localhost'
export OLLAMACHAT_TODOT_TEST_URL='http://127.0.0.1:19282/v1' OLLAMACHAT_TODOT_TEST_MODEL="$model" OLLAMACHAT_TODOT_EVAL_TRACE="$PWD/$run.jsonl"
llama/llama-b13722/llama-server -m "$gguf" --alias "$model" -ngl 0 -c 8192 -np 1 -t 7 -tb 7 "${template[@]}" --reasoning off --temp 0.1 --seed 42 --host 127.0.0.1 --port 19281 > "$run-llama.log" 2>&1 & pid=$!
python3 trace_proxy.py "$run-transport" > "$run-proxy.log" 2>&1 & relay=$!
trap 'kill "$pid" "$relay" 2>/dev/null || true' EXIT
for i in $(seq 1 60); do curl --noproxy '*' -sf http://127.0.0.1:19282/health >/dev/null && break; sleep 1; done
curl --noproxy '*' -sf http://127.0.0.1:19282/health >/dev/null
cd "$checkout"
set +e
dotnet ChatClient.Tests/bin/Release/net10.0/ChatClient.Tests.dll -class ChatClient.Tests.ToDotSmallModelExperimentTests > "../$run-test.log" 2>&1; result=$?
tail -6 "../$run-test.log"; exit "$result"
