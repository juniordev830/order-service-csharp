# Candidato educacional interno 0.2.0

Aplicação .NET 8 local, sem dependências externas de runtime além dos
frameworks compartilhados .NET/ASP.NET Core. ZIP de fontes somente;
não inclui runtimes, DLLs, dados, segredos ou ferramentas de teste.
Não há licença autoral declarada: não é um pacote autorizado para redistribuição.

Na raiz do clone, com Python 3 e SDK .NET 8:

```sh
python3 scripts/package_candidate.py order-candidato-0.2.0.zip
python3 scripts/test_candidate.py
```

O verificador cria dois ZIPs idênticos, confere manifesto SHA-256, restaura
com fontes NuGet vazias, compila o código extraído e executa a CLI real.
Também inicia a API em loopback com token descartável fictício e verifica
autenticação, criação, agregados anônimos e cancelamento. Mede a mediana de
cinco consultas HTTP após aquecimento, com 100, 500, 1.000 e 10.000 registros
sintéticos. A extração também verifica o limite: 10.000 registros admitidos,
o seguinte retorna 507, duplicados continuam em 409 e uma transição permanece
possível no catálogo cheio. Inclui transporte e serialização, não representa SLA.

Mudança de contrato desde 0.1.1: antes o número de pedidos não era limitado;
agora novas inclusões acima de 10.000 são recusadas. Não há remoção automática.
Para reverter, recompile a versão anterior, que não oferece essa proteção.
O repositório e a fila em memória são voláteis, sem backup durável nem migração. Nunca exponha o servidor
fora do loopback ou use dados reais de clientes. Não é serviço comercial
de pedidos, meio de pagamento, nem autorização para deploy.
