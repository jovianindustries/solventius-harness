import json
import os
import shlex
from pathlib import Path
from typing import override

from pydantic import Field

from harbor.agents.installed.base import BaseInstalledAgent, with_prompt_template
from harbor.agents.options import InstalledAgentOptions
from harbor.environments.base import BaseEnvironment
from harbor.models.agent.context import AgentContext, ModelUsage

REPO_ROOT = Path(__file__).resolve().parents[2]
REMOTE_DIR = "/installed-agent/solv"
REMOTE_BIN = f"{REMOTE_DIR}/solv"
RESULT_FILE = "solv-result.json"
HOST_CA_FILE = Path("/etc/ssl/certs/ca-certificates.crt")
REMOTE_CA_FILE = f"{REMOTE_DIR}/ca-certificates.crt"
CA_CHECK = "test -s /etc/ssl/certs/ca-certificates.crt || test -s /etc/pki/tls/certs/ca-bundle.crt || test -s /etc/ssl/cert.pem"

DEPENDENCIES = {
    "apt-get": "apt-get update && DEBIAN_FRONTEND=noninteractive apt-get install -y libstdc++6 ca-certificates",
    "apk": "apk add --no-cache libstdc++ libgcc ca-certificates",
    "dnf": "dnf install -y libstdc++ ca-certificates",
    "yum": "yum install -y libstdc++ ca-certificates",
}


class SolvOptions(InstalledAgentOptions):
    endpoint: str = Field(
        default="http://host.docker.internal:11434/",
        description="Root address of the model server, as the container sees it.",
    )
    backend_type: str | None = Field(default=None, description="solv backend type; empty = detect.")
    api_key_env: str | None = Field(default=None, description="Name of the host variable that holds the API key.")
    context_size: int | None = Field(default=None, description="user_models context_size override.")
    max_tokens: int | None = Field(default=None, description="user_models max_tokens override.")
    thinking: str = Field(
        default="default",
        description="Reasoning for the model: low, medium, high (sent as the reasoning level), on, off, or default (server setting).",
    )
    approval: str = Field(default="allow-all", description="solv --approval value.")
    max_steps: int | None = Field(default=None, description="solv --max-steps; empty = solv default.")
    timeout_min: float = Field(
        default=180,
        description="solv --timeout. High on purpose: the task's own agent timeout is the real limit.",
    )
    wall_timeout_min: float | None = Field(default=None, description="solv --wall-timeout.")
    binary_dir: str = Field(
        default=str(REPO_ROOT / "publish" / "bench"),
        description="Folder with linux-x64/solv and linux-x64-musl/solv.",
    )


class SolvAgent(BaseInstalledAgent):
    options_model = SolvOptions
    _ca_file: str | None = None

    @staticmethod
    @override
    def name() -> str:
        return "solv"

    @override
    def get_version_command(self) -> str | None:
        return f"{REMOTE_BIN} --version"

    @override
    def parse_version(self, stdout: str) -> str:
        lines = [line.strip() for line in stdout.splitlines() if line.strip()]
        return lines[-1] if lines else stdout.strip()

    @property
    def _opts(self) -> SolvOptions:
        return self.options

    def _model_id(self) -> str:
        if not self.model_name:
            raise ValueError("Give the model with -m <model id as the server lists it>.")
        return self.model_name

    def _settings(self) -> str:
        opts = self._opts
        backend = {"id": "bench", "endpoint": opts.endpoint}
        if opts.backend_type:
            backend["type"] = opts.backend_type
        if opts.api_key_env:
            backend["api_key_env"] = opts.api_key_env
        model = {"id": self._model_id()}
        if opts.context_size:
            model["context_size"] = opts.context_size
        if opts.max_tokens:
            model["max_tokens"] = opts.max_tokens
        settings = {
            "user_settings": {
                "backends": [backend],
                "user_models": [model] if len(model) > 1 else [],
                "check_for_updates": False,
                "save_sessions": False,
                "enable_logging": True,
                "sub_agents": False,
                "memory": False,
                "search_providers": [],
                "active_search_provider": "",
            },
            "app_state": {"active_model": self._model_id()},
        }
        thinking = opts.thinking.strip().lower()
        if thinking in ("on", "off"):
            settings["app_state"]["model_thinking"] = {self._model_id(): {"enabled": thinking == "on"}}
        elif thinking and thinking != "default":
            settings["app_state"]["model_thinking"] = {self._model_id(): {"level": thinking}}
        return json.dumps(settings, indent=2)

    async def _is_musl(self, environment: BaseEnvironment) -> bool:
        result = await environment.exec(
            command="[ -f /etc/alpine-release ] || (ldd --version 2>&1 | grep -qi musl)",
            user="root",
        )
        return result.return_code == 0

    async def _install_dependencies(self, environment: BaseEnvironment) -> None:
        manager = await self._get_system_package_manager(environment)
        if manager in DEPENDENCIES:
            await self.exec_as_root(environment, command=DEPENDENCIES[manager])

    @override
    async def install(self, environment: BaseEnvironment) -> None:
        folder = "linux-x64-musl" if await self._is_musl(environment) else "linux-x64"
        binary = Path(self._opts.binary_dir) / folder / "solv"
        if not binary.is_file():
            raise FileNotFoundError(f"solv binary not found: {binary}. Run bench/terminal-bench/build.ps1 first.")
        await self.exec_as_root(environment, command=f"mkdir -p {REMOTE_DIR}/.solv")
        await environment.upload_file(binary, REMOTE_BIN)
        await self._provide_ca_file(environment)
        await self.exec_as_root(environment, command=f"chmod -R a+rwX {REMOTE_DIR} && chmod a+rx {REMOTE_BIN}")
        check = await environment.exec(command=f"{REMOTE_BIN} --version", user="root")
        if check.return_code != 0:
            await self._install_dependencies(environment)
            await self.exec_as_root(environment, command=f"{REMOTE_BIN} --version")

    async def _provide_ca_file(self, environment: BaseEnvironment) -> None:
        own = await environment.exec(command=CA_CHECK, user="root")
        if own.return_code == 0 or not HOST_CA_FILE.is_file():
            return
        await environment.upload_file(HOST_CA_FILE, REMOTE_CA_FILE)
        self._ca_file = REMOTE_CA_FILE

    @override
    async def configure(self, environment: BaseEnvironment) -> None:
        await self._upload_config_text(
            environment,
            content=self._settings(),
            remote_path=f"{REMOTE_DIR}/.solv/settings.json",
            filename="settings.json",
        )
        await self.exec_as_root(
            environment,
            command=(
                f"chmod a+rw {REMOTE_DIR}/.solv/settings.json && "
                f"mkdir -p /logs/agent/solv-logs && chmod a+rwx /logs/agent/solv-logs && "
                f"rm -rf {REMOTE_DIR}/.solv/logs && ln -s /logs/agent/solv-logs {REMOTE_DIR}/.solv/logs"
            ),
        )

    def _command(self) -> str:
        opts = self._opts
        args = [
            REMOTE_BIN,
            "--prompt", "-",
            "--approval", opts.approval,
            "--model", self._model_id(),
            "--timeout", str(opts.timeout_min),
            "--json", f"/logs/agent/{RESULT_FILE}",
        ]
        if opts.max_steps:
            args += ["--max-steps", str(opts.max_steps)]
        if opts.wall_timeout_min:
            args += ["--wall-timeout", str(opts.wall_timeout_min)]
        return (
            "mkdir -p /logs/agent; "
            f"printf '%s' \"$SOLV_TASK\" | {shlex.join(args)} 2>&1 | tee /logs/agent/solv.txt; "
            "rc=$?; "
            "echo \"solv exit code: $rc\" >> /logs/agent/solv.txt; "
            "exit 0"
        )

    @override
    @with_prompt_template
    async def run(self, instruction: str, environment: BaseEnvironment, context: AgentContext) -> None:
        env = {"SOLV_TASK": instruction}
        key_name = self._opts.api_key_env
        if key_name and os.environ.get(key_name):
            env[key_name] = os.environ[key_name]
        if self._ca_file:
            env["SSL_CERT_FILE"] = self._ca_file
        await self.exec_as_agent(environment, command=self._command(), env=env)

    @override
    def populate_context_post_run(self, context: AgentContext) -> None:
        path = self.logs_dir / RESULT_FILE
        if not path.is_file():
            context.metadata = {"solv_status": "no_result_file"}
            return
        try:
            result = json.loads(path.read_text(encoding="utf-8"))
        except (OSError, ValueError) as error:
            context.metadata = {"solv_status": f"unreadable_result_file: {error}"}
            return
        tokens = result.get("tokens", {})
        context.n_input_tokens = tokens.get("input")
        context.n_cache_tokens = tokens.get("cached")
        context.n_output_tokens = tokens.get("output")
        context.model_usage = {
            name: ModelUsage(
                n_input_tokens=usage.get("input", 0),
                n_cache_tokens=usage.get("cached", 0),
                n_output_tokens=usage.get("output", 0),
            )
            for name, usage in result.get("tokens_by_model", {}).items()
        }
        context.metadata = {
            "solv_status": result.get("status"),
            "solv_exit_code": result.get("exit_code"),
            "solv_version": result.get("version"),
            "steps": result.get("steps"),
            "tool_calls": result.get("tool_calls"),
            "model_seconds": result.get("model_seconds"),
            "tool_seconds": result.get("tool_seconds"),
            "active_seconds": result.get("active_seconds"),
            "wall_seconds": result.get("wall_seconds"),
        }
