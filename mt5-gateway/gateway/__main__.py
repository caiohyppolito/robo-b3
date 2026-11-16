"""Uso: python -m gateway  (variáveis de ambiente no README)."""

import uvicorn

from .app import create_app
from .config import Settings

if __name__ == "__main__":
    settings = Settings.from_env()
    # Diz em que configuracao o conector subiu. Sem isto, "ordens desligadas" ou "teto de 1
    # contrato" so aparecem quando uma ordem e recusada -- e ai o sinal daquela barra ja foi.
    # Nunca o token: so o que muda o comportamento.
    print(
        f"INFO:     conector: ordens={settings.orders}, teto por ordem "
        f"{settings.max_contracts} contratos futuros e {settings.max_shares} em bolsa, "
        f"fake={settings.fake}, porta={settings.port}",
        flush=True,
    )
    uvicorn.run(create_app(settings), host=settings.host, port=settings.port, log_level="info")
