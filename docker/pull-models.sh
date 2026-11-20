#!/usr/bin/env sh
set -eu

ollama pull qwen3:8b
ollama pull nomic-embed-text

expected_digest='500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41'
ollama_api=${OLLAMA_HOST:-http://127.0.0.1:11434}
case "$ollama_api" in
	http://*|https://*) ;;
	*) ollama_api="http://$ollama_api" ;;
esac
ollama_api=${ollama_api%/}
digest=$(curl --fail --silent --show-error "$ollama_api/api/tags" | python3 -c 'import json, sys; models=json.load(sys.stdin)["models"]; print(next((model["digest"] for model in models if model["name"] == "qwen3:8b"), ""))')

if [ -z "$digest" ]; then
	echo 'Ollama did not report the pulled qwen3:8b model.' >&2
	exit 1
fi
if [ "$digest" != "$expected_digest" ]; then
	echo "qwen3:8b digest mismatch. Expected $expected_digest; found $digest. Review the model decision before continuing." >&2
	exit 1
fi

printf 'Verified qwen3:8b digest %s.\n' "$digest"
