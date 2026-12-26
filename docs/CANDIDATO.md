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

Escolha um destino novo em uma pasta confiável. As fontes devem ser arquivos
regulares sem links simbólicos ou múltiplos hard links; o empacotador confere
a identidade do descritor ao abrir. O ZIP nasce com permissão máxima 0600
em POSIX e o checksum é calculado a partir do descritor escrito. Em caso
de falha, o candidato incompleto é removido sem remover destinos preexistentes
ou substituídos. Isso não protege uma árvore sob alterações concorrentes
adversárias; em Windows, controle também as permissões da pasta.

O verificador cria dois ZIPs idênticos, confere manifesto SHA-256, restaura
com fontes NuGet vazias, compila o código extraído e executa a CLI real.
Também inicia a API em loopback com token descartável fictício e verifica
autenticação, criação, agregados anônimos e cancelamento. A suíte HTTP também verifica que parâmetros de listagem desconhecidos, repetidos ou vazios são recusados antes da consulta. Mede a mediana de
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
