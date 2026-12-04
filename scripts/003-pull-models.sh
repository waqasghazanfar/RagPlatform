#!/usr/bin/env sh
set -eu

# Ollama tags are mutable: pin the reviewed digests. Changing the embedding model's weights
# invalidates every stored vector, so a mismatch must stop provisioning.
models='qwen3:8b=500a1f067a9f782620b40bee6f7b0c89e17ae61f686b92c24933e4ca4b2b8b41
bge-m3=7907646426070047a77226ac3e684fbbe8410524f7b4a74d02837e43f2146bab'

ollama_api=${OLLAMA_HOST:-http://127.0.0.1:11434}
case "$ollama_api" in
	http://*|https://*) ;;
	*) ollama_api="http://$ollama_api" ;;
esac
ollama_api=${ollama_api%/}
tags=$(curl --fail --silent --show-error "$ollama_api/api/tags")

for entry in $models; do
	name=${entry%%=*}
	expected_digest=${entry#*=}
	digest=$(printf '%s' "$tags" | python3 -c 'import json, sys; name=sys.argv[1]; models=json.load(sys.stdin)["models"]; print(next((model["digest"] for model in models if model["name"] in (name, name + ":latest")), ""))' "$name")

	if [ -z "$digest" ]; then
		ollama pull "$name"
		tags=$(curl --fail --silent --show-error "$ollama_api/api/tags")
		digest=$(printf '%s' "$tags" | python3 -c 'import json, sys; name=sys.argv[1]; models=json.load(sys.stdin)["models"]; print(next((model["digest"] for model in models if model["name"] in (name, name + ":latest")), ""))' "$name")
		if [ -z "$digest" ]; then
			echo "Ollama did not report the pulled $name model." >&2
			exit 1
		fi
	fi
	if [ "$digest" != "$expected_digest" ]; then
		echo "$name digest mismatch. Expected $expected_digest; found $digest. Review the model decision before continuing." >&2
		exit 1
	fi

	printf 'Verified %s digest %s.\n' "$name" "$digest"
done
