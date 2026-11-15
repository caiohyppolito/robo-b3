"""Configuração por variáveis de ambiente (nunca por arquivo versionado)."""

from __future__ import annotations

import os
from dataclasses import dataclass, field


@dataclass(frozen=True)
class Settings:
    token: str
    host: str = "127.0.0.1"
    port: int = 8765
    fake: bool = False
    # Horário do servidor da corretora em relação ao UTC (B3/Clear: -3).
    server_utc_offset_hours: int = -3
    # Séries contínuas de futuros, em ordem de preferência ({root} vira WIN, WDO...).
    continuous_patterns: tuple[str, ...] = field(default=("{root}$N", "{root}$"))
    # Caminho do terminal64.exe a usar. Nulo deixa a biblioteca escolher.
    #
    # Existe por causa de 15/11/2026: esta máquina roda quatro terminais ao mesmo tempo (três do
    # projeto copy-exness e o da Clear), e `initialize()` sem caminho se conecta ao primeiro que
    # encontra. O conector acordou ligado a uma conta Exness em USD, sem símbolo da B3, e respondia
    # 404 a todo pedido de WIN e WDO. Com vários terminais abertos, não escolher é escolher no sorteio.
    mt5_path: str | None = None
    # Envio de ordens: "off" (padrão), "demo" (só conta demo) ou "real" (só conta real).
    orders: str = "off"
    # Teto por ordem, independente do robô.
    max_contracts: int = 2
    max_shares: int = 1000

    @staticmethod
    def from_env() -> "Settings":
        token = os.environ.get("ROBOB3_GATEWAY_TOKEN", "").strip()
        if len(token) < 16:
            raise SystemExit("Defina ROBOB3_GATEWAY_TOKEN com pelo menos 16 caracteres (o mesmo de Mt5Gateway:Token na API).")

        host = os.environ.get("ROBOB3_GATEWAY_HOST", "127.0.0.1")
        if host not in ("127.0.0.1", "localhost", "::1"):
            raise SystemExit("Por segurança, o conector só escuta em localhost.")

        orders = os.environ.get("ROBOB3_ORDERS", "off").strip().lower()
        if orders not in ("off", "demo", "real"):
            raise SystemExit("ROBOB3_ORDERS deve ser off, demo ou real.")

        mt5_path = os.environ.get("ROBOB3_MT5_PATH", "").strip() or None
        if mt5_path and not os.path.isfile(mt5_path):
            raise SystemExit(f"ROBOB3_MT5_PATH não aponta para um arquivo: {mt5_path}")

        patterns = os.environ.get("ROBOB3_CONTINUOUS_PATTERNS")
        return Settings(
            token=token,
            host=host,
            port=int(os.environ.get("ROBOB3_GATEWAY_PORT", "8765")),
            fake=os.environ.get("ROBOB3_GATEWAY_FAKE", "").lower() in ("1", "true", "sim"),
            server_utc_offset_hours=int(os.environ.get("ROBOB3_SERVER_UTC_OFFSET", "-3")),
            continuous_patterns=tuple(p.strip() for p in patterns.split(",")) if patterns else ("{root}$N", "{root}$"),
            mt5_path=mt5_path,
            orders=orders,
            max_contracts=int(os.environ.get("ROBOB3_MAX_CONTRACTS", "2")),
            max_shares=int(os.environ.get("ROBOB3_MAX_SHARES", "1000")),
        )
