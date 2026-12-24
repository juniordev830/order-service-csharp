# Candidato educacional interno 0.1.1

Aplicação .NET 8 local, sem dependências externas de runtime além dos
frameworks compartilhados .NET/ASP.NET Core. ZIP de fontes somente;
não inclui runtimes, DLLs, dados, segredos ou ferramentas de teste.
Não há licença autoral declarada: não é um pacote autorizado para redistribuição.

Na raiz do clone, com Python 3 e SDK .NET 8:

```sh
python3 scripts/package_candidate.py order-candidato-0.1.1.zip
python3 scripts/test_candidate.py
```

O verificador cria dois ZIPs idênticos, confere manifesto SHA-256, restaura
com fontes NuGet vazias, compila o código extraído e executa a CLI real.
Também inicia a API em loopback com token descartável fictício e verifica
autenticação, criação, agregados anônimos e cancelamento. Mede a mediana de
cinco consultas HTTP após aquecimento, com 100, 500 e 1.000 registros
sintéticos. Inclui transporte e serialização, não representa SLA.

Para reverter, recompile a versão anterior. O repositório e a fila em memória
são voláteis, sem backup durável nem migração. Nunca exponha o servidor
fora do loopback ou use dados reais de clientes. Não é serviço comercial
de pedidos, meio de pagamento, nem autorização para deploy.
