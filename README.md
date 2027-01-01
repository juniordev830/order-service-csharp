# Order Service C#

**Navegação** · [Tecnologias](#tecnologias) · [Requisitos e execução](#requisitos-e-execução) · [Regras de negócio](#regras-de-negócio) · [Código e estudo](docs/ENGENHARIA_REVERSA.md)

Projeto educacional de Engenharia de Software em **C# e .NET 8** que modela pedidos com regras de negócio, transições de estado atômicas e testes de concorrência. Inclui demonstração em console e uma API HTTP local autenticada, ambas com dados em memória: **não usa banco de dados nem persiste pedidos entre execuções**.

## Mapa da arquitetura

<!-- mapa-arquitetura: referencia-2026-12-17 -->

A [demonstração de console](Program.cs) usa pedidos em memória. A [classe do repositório](OrderRepository.cs) concentra as operações de estado; as consultas e resumos operam sobre os pedidos retornados. A interface HTTP local opcional utiliza o mesmo repositório; não há persistência.

```mermaid
flowchart TD
  subgraph MAPA["Fluxo do projeto"]
    A("Demonstração / resumo JSON<br/>Program.cs")
    H("API HTTP local autenticada, valida JSON e Unicode<br/>OrderHttpApi.cs")
    Q("Fila limitada e worker assíncrono<br/>OrderCommandProcessor.cs")
    B("Modelos e estados<br/>Order.cs")
    C("Catálogo em memória, texto validado, até 10 mil pedidos<br/>OrderRepository.cs")
    D("Consulta e agrupamento<br/>OrderInsights.cs")
    E("Resumo financeiro / contagens sem valores<br/>OrderFinancials.cs")
    A -->|"cadastra e muda estado em"| C
    H -->|"admite mutações e aguarda recibo"| Q
    Q -->|"executa mutação atômica"| C
    H -->|"confere filtros de status/faixa de valor e consulta"| D
    H -->|"resumo agregado"| E
    C -->|"armazena pedidos do modelo"| B
    A -->|"usa consulta de"| D
    D -->|"lê uma visão de"| C
    E -->|"lê uma visão de"| C
    H -->|"contagem histórica por instante"| C
  end
  subgraph PCK["Distribuição educacional interna"]
    S("Fontes permitidas") --> P("Coleta limitada e rechecagem da origem<br/>scripts/package_candidate.py")
    P --> T("ZIP temporário privado<br/>CRC + rechecagem")
    T --> Z("Publicação exclusiva + manifesto SHA-256")
  end
  classDef card fill:#f1f3ff,stroke:#8b80ad,color:#222440
  classDef output fill:#e6f4ea,stroke:#82a993,color:#20362b
  class A,B,C,D,H,Q card
  class E output
  style MAPA fill:#e4e8fb,stroke:#9b8cba,color:#232642
```

## Tecnologias

- C# / .NET 8 e records imutáveis
- xUnit para testes automatizados
- ASP.NET Core 8 (framework compartilhado, sem pacote adicional) para HTTP local
- GitHub Actions para build, testes e auditoria de pacotes NuGet

## Requisitos e execução

Instale o .NET SDK 8. Na raiz do repositório:

```bash
dotnet restore
dotnet build --no-restore --configuration Release
dotnet run --no-build --configuration Release
```

### O que conferir na primeira execução

A demonstração começa com um pedido fictício em `PENDING`, depois imprime
`CONFIRMED`, `SHIPPED` e `DELIVERED`, nessa ordem. Procure pelo ID
`ORD-2026-001` nas três linhas e por `Delivered: 1` no fechamento.
A linha `Orders: 1` traz o valor registrado, cuja apresentação segue a
configuração regional do ambiente.

Execute o mesmo `dotnet run` novamente: você verá o mesmo pedido e a mesma
contagem, não dois pedidos. Cada processo cria um repositório novo em memória.
O exemplo confirma a máquina de estados, não uma cobrança ou entrega real.

Se o build ou a execução não encontrar o projeto, confira se você está no
diretório que contém `OrderService.csproj`. Use o comando de testes da seção
[Testes](#testes) para validar também os casos de erro e concorrência, que
não são mostrados pela execução de demonstração.

### Resumo de demonstração sem identificadores

```bash
dotnet run --project OrderService.csproj -- --summary
```

Retorna apenas JSON com `totalOrders`, `recordedAmount` e
`countsByStatus` (incluindo os estados com zero). Na amostra há um pedido
entregue com valor registrado de 299,99; não há ID, nome do cliente ou histórico
na saída. O valor é decimal, não indica pagamento, receita ou moeda. O comando
`--help` mostra a sintaxe sem rodar a demonstração, e opções inválidas retornam
2. Sem argumentos, o exemplo anterior é preservado.

## API local opcional

A API usa transporte HTTP assíncrono do ASP.NET Core. Criações e transições
são admitidas em uma fila local limitada a 64 comandos aguardando (mais um em
execução). Um único worker assíncrono consome a fila e aplica as regras de
domínio atômicas existentes; o HTTP aguarda o recibo efetivo, nunca retorna
sucesso antes da mutação. Fila cheia ou encerrada retorna 503
`command_queue_unavailable`, sem aceitar a operação. Leituras continuam
consultando snapshots coerentes, sem esperar comandos ainda não executados.

O cancelamento antes da admissão rejeita o comando; após aceito, o comando
não é removido mesmo se o cliente desconectar. Nesse caso, consulte o estado
pelo ID antes de tentar novamente. O encerramento normal fecha a entrada e
drena os comandos aceitos dentro do prazo do host; interrupção abrupta ou
prazo excedido pode perder dados e comandos. A fila é volátil; não garante
entrega durável, idempotência após reinício ou processamento distribuído.

Configure um token aleatório de 32–128 caracteres ASCII imprimíveis, mantendo-o
fora do Git. Por exemplo, em Bash, digite um token próprio sem eco:

```bash
read -rs ORDER_SERVICE_TOKEN
export ORDER_SERVICE_TOKEN
dotnet run --project OrderService.csproj -- --serve 5080
```

A aplicação inicia vazia apenas em `http://127.0.0.1:5080`; não há token padrão.
O catálogo admite até 10.000 pedidos por instância, inclusive cancelados e entregues.
A porta opcional deve estar entre 1024 e 65535. Em outro terminal, configure o
mesmo token e execute consultas com `Authorization: Bearer <token>`.
Não coloque dados reais de clientes neste demonstrador.

| Método e caminho | Entrada | Resposta |
|---|---|---|
| POST /orders | `{"orderId":"DEMO-1","customerName":"Exemplo","totalAmount":49.90}` | 201, recibo de criação atômico (PENDING) |
| GET /summary/orders/counts | token obrigatório | 200, contagens por situação sem valores ou identificação; 400 se houver filtros |
| GET /summary/orders/counts/as-of | at obrigatório (UTC) | 200, contagens de situações registradas até o instante; 400 entrada inválida |
| GET /summary/orders | token obrigatório | 200, resumo financeiro agregado, sem IDs, nomes ou histórico; 422 em overflow |
| GET /orders | status opcional, page (0+), pageSize (1–100), minAmount e maxAmount juntos | 200, snapshot e indicadores |
| GET /orders/DEMO-1 | ID | 200, pedido e histórico coerentes |
| PATCH /orders/DEMO-1/status | `{"nextStatus":"CONFIRMED","expectedStatus":"PENDING"}` | 200, recibo de transição |

`GET /orders` aceita somente `status`, `page`, `pageSize`, `minAmount` e `maxAmount`, mantendo nomes de parâmetros sem distinção de maiúsculas/minúsculas. Parâmetros desconhecidos, repetidos (inclusive variantes de caixa), vazios ou inválidos retornam 400 `invalid_filter`, sem devolver pedidos. A ausência dos parâmetros preserva os filtros e a paginação padrão.

Use `GET /orders?minAmount=20.00&maxAmount=50.00&status=PENDING` para selecionar um intervalo inclusivo de valores registrados antes da paginação. Os dois limites são obrigatórios juntos, não negativos, com ponto decimal, até 28 dígitos (sem separadores de milhar, expoentes ou sinais); limite invertido retorna 400. Os indicadores globais continuam abrangendo todos os pedidos, e `matchingAmount` abrange a seleção inteira. Os dois endpoints de resumo sem referência recusam parâmetros (400), evitando que uma consulta com filtro incorreto retorne totais globais. Valores simulados, não pagamentos reais.

`GET /summary/orders/counts/as-of?at=2027-01-01T00:00:00Z` retorna apenas
quantidade e contagens por estado, incluindo zeros, sob a mesma trava do
histórico. Somente UTC ISO com segundos e fração opcional de até 7 dígitos;
limite inclusivo, pedidos criados depois excluídos, empates por sequência
registrada. Não aceita outros filtros. É uma visão dos eventos registrados
na instância atual, não previsão nem recuperação de dados perdidos após
reinício. Nada é alterado e nenhuma informação individual é retornada.

IDs HTTP aceitam letras/dígitos ASCII, hífen e sublinhado (1–80 caracteres);
nomes têm até 200 unidades UTF-16 e status têm até 32. Corpo limitado a 16 KiB. Campos JSON não reconhecidos ou repetidos (inclusive variantes de caixa)
são recusados. UTF-8 inválido ou escapes Unicode com substitutos isolados em nomes de campos ou valores retornam 400 `invalid_request`, sem admitir o comando nem alterar o histórico. Envie JSON UTF-8 com Content-Type apropriado; tipo ou codificação
incompatível retorna 415. Sem token válido: 401; entrada inválida: 400;
pedido inexistente: 404; duplicidade ou transição concorrente: 409; overflow
de relatório: 422. Requisições grandes retornam 413. Fila cheia/encerrada retorna
503. Catálogo cheio retorna 507
`order_catalog_full` para novos IDs, sem remover nem modificar pedidos existentes;
IDs duplicados continuam retornando 409. Leituras e transições válidas permanecem
disponíveis. Não repita criação indiscriminadamente ao receber 507; o catálogo
continua cheio até o encerramento da instância (todos os dados são voláteis).
Respostas não devem ser cacheadas. A API rejeita Host diferente de 127.0.0.1; nem configurações
externas nem variáveis de ambiente podem adicionar listeners por padrão.
Logs HTTP não contêm IDs, nomes ou credenciais porque estão desabilitados.

Exemplo local (dados fictícios):

```bash
curl -H "Authorization: Bearer $ORDER_SERVICE_TOKEN" \
  -H 'Content-Type: application/json' \
  -d '{"orderId":"DEMO-1","customerName":"Exemplo","totalAmount":49.90}' \
  http://127.0.0.1:5080/orders
```

Este token concede acesso a todos os pedidos da instância, sem identidade
individual ou permissões por usuário. Não exponha a API por proxy, rede ou
internet: TLS, identidade/autorização granular, persistência, limites operacionais de
requisições, logs seguros e observabilidade ainda são pendências. Reiniciar perde
todos os dados. Não realiza pagamentos.

## Regras de negócio

O `OrderRepository` oferece:

- `AddOrder(Order)`: valida ID, cliente, total maior que zero e status conhecido; normaliza espaços e o status para maiúsculas; rejeita IDs duplicados.
- `AddOrderWithHistory(Order)`: cria o pedido e captura o recibo de criação no mesmo lock; mudanças posteriores não alteram o recibo.
- `GetOrderById(string)`: busca por ID; retorna `null` para ID ausente ou vazio.
- `GetAllOrders()`: devolve um snapshot somente de leitura, independente das alterações posteriores.
- `UpdateOrderStatus(string orderId, string nextStatus)`: altera o status atomicamente ou rejeita transições inválidas. Aceita diferenças de caixa e espaços nas extremidades; repetir o status atual é idempotente.
- `UpdateOrderStatus(orderId, nextStatus, expectedStatus)`: use o estado que foi lido antes da operação. Se ele já mudou, recebe `InvalidOperationException` sem alterar o pedido. A comparação e a mudança ocorrem juntas na mesma instância em memória.

O cadastro valida o texto bruto antes de remover espaços nas extremidades.
Controles, separadores Unicode de linha/parágrafo e unidades UTF-16 substitutas
isoladas no ID, nome ou status são recusados sem criar pedido ou histórico.
A mesma validação protege o ID e os status fornecidos em uma transição.
As mutações da biblioteca também limitam o texto bruto a 80 unidades UTF-16
para ID, 200 para nome e 32 para status (incluindo espaços nas extremidades,
antes da normalização). Um emoji representado por par substituto ocupa duas
unidades. Entradas acima desses limites são rejeitadas sem consumir capacidade
ou modificar histórico. A regra de caracteres ASCII para IDs é adicional e
específica da rota HTTP; a biblioteca ainda aceita IDs Unicode.
Acentos, emojis válidos e espaços comuns continuam aceitos; as consultas mantêm
a normalização existente. Veja a
[especificação](docs/specs/campos-textuais-pedido.md).

### Máquina de estados do pedido

| Status atual | Próximos estados permitidos |
| --- | --- |
| `PENDING` | `CONFIRMED`, `CANCELLED` |
| `CONFIRMED` | `SHIPPED`, `CANCELLED` |
| `SHIPPED` | `DELIVERED` |
| `DELIVERED` | Nenhum (terminal) |
| `CANCELLED` | Nenhum (terminal) |

`AddOrder` aceita os cinco status conhecidos para permitir carregar pedidos existentes. `UpdateOrderStatus` bloqueia retrocessos e cancelamentos após o envio.

**Exemplo de integração:**

```csharp
var repository = new OrderRepository();
repository.AddOrder(new Order("ORD-42", "Cliente Exemplo", 49.90m, "PENDING"));

var confirmado = repository.UpdateOrderStatus("ORD-42", "CONFIRMED");
var enviado = repository.UpdateOrderStatus("ORD-42", "SHIPPED");
Console.WriteLine(enviado.Status); // SHIPPED
```

Status desconhecidos e IDs vazios causam `ArgumentException`. IDs inexistentes em atualizações causam `KeyNotFoundException`; transições proibidas causam `InvalidOperationException`. Em todos esses casos, o pedido permanece inalterado.

## Consistência e limites

O repositório mantém uma lista em ordem de inclusão e um índice por ID, ambos protegidos pelo mesmo `lock` da instância. Leitura, criação e atualização usam o mesmo lock, evitando estados intermediários observáveis dentro da instância. Uma transição cria um novo record `Order`, preservando os snapshots anteriores.

Desde o candidato 0.2.0, o catálogo tem capacidade padrão e máxima de 10.000 pedidos.
Para testes ou instâncias menores, use `new OrderRepository(capacity: 100)`;
capacidades fora de 1–10.000 são inválidas. A verificação de capacidade ocorre
sob o mesmo lock da inclusão, após a validação e a checagem de ID duplicado.
Uma criação além do limite lança `OrderCapacityExceededException` sem reservar
ID, criar histórico ou substituir registro. Cada pedido tem no máximo quatro
eventos de histórico pela máquina de estados. Esse limite de registros não
constitui orçamento total de memória para um processo ou limite de taxa HTTP.

`GetOrderHistory(id)` devolve uma cópia somente de leitura do cadastro inicial e
das transições concluídas. Cada evento registra o ID do pedido, a sequência
por pedido, o status anterior e o novo status, além do horário UTC. Se o
relógio recuar, o evento conserva o último horário do pedido até o relógio
alcançá-lo; a sequência indica a ordem de eventos com o mesmo horário.
Repetições sem mudança e operações rejeitadas não geram eventos. O histórico
fica apenas na instância do repositório em memória, sem nomes de clientes ou valores.

Quando a tela precisar combinar o pedido com seu histórico, use
`GetOrderWithHistory(id)`. A consulta captura ambos sob o mesmo lock, de modo
que o status do pedido é o do último evento da fotografia. Um ID ausente ou
em branco retorna `null`. Veja a
[especificação](docs/specs/consulta-coerente-do-pedido.md).

Para receber o status e o histórico da própria atualização (sem uma segunda
consulta), use `UpdateOrderStatusWithHistory(id, nextStatus, expectedStatus)`.
A resposta não incorpora uma transição posterior feita por outro chamador.
Veja os [critérios](docs/specs/recibo-de-transicao.md).

**Não há** banco, identidade individual, autenticação de produção, eventos de integração, auditoria persistente, transações distribuídas ou coordenação entre múltiplas instâncias. A API tem somente um token local de operador. O mecanismo não é pronto para produção e o exemplo não realiza cobranças, remessas ou entregas reais.

## Testes

```bash
dotnet test tests/OrderService.Tests/OrderService.Tests.csproj --configuration Release
```

A suíte verifica inclusão, leitura, validação, IDs duplicados, normalização, concorrência de criação, transições permitidas e proibidas, estados terminais, idempotência, atomicidade de atualizações concorrentes e snapshots imutáveis.

O workflow `.github/workflows/ci.yml` executa build e testes em pull requests. Também verifica vulnerabilidades das dependências NuGet da aplicação e da suíte
de testes, incluindo dependências transitivas.

## Próximas etapas

- Separar regras de negócio em uma camada de serviço e repositório persistente.
- Persistir histórico de status e avaliar eventos de integração.
- Evoluir a API local somente após identidade individual, autorização, TLS, limites de requisições e testes de integração.
- Adicionar observabilidade, operações idempotentes persistentes e tratamento de concorrência entre instâncias.

Projeto de portfólio mantido na conta [juniordev830](https://github.com/juniordev830).


## Relatórios de pedidos e paginação

O novo módulo `OrderInsights.cs` calcula um **relatório somente de leitura**, a partir de uma fotografia dos pedidos em memória. O relatório informa quantidade total, soma dos valores e contagem por status. A consulta aceita filtro por status, página a partir de zero e tamanho de página entre 1 e 100.

```csharp
var repository = new OrderRepository();
repository.AddOrder(new Order("ORD-001", "Cliente demonstrativo", 25m, "PENDING"));
var report = OrderInsights.Query(repository, status: "PENDING", page: 0, pageSize: 10);
Console.WriteLine(report.TotalOrders); // 1
Console.WriteLine(report.TotalMatching); // 1
Console.WriteLine(report.CountsByStatus["PENDING"]); // 1
```

Para consultar pedidos por faixa de valor registrado, use
`OrderInsights.QueryByAmount(repository, minimumAmount: 20m, maximumAmount: 50m, status: "PENDING")`.
Os limites são inclusivos e podem ser iguais; valores mínimos negativos e faixas
invertidas são recusados. A faixa e o status são aplicados antes da paginação:
`TotalMatching` conta apenas os pedidos selecionados, mas os totais gerais e as
contagens por status ainda representam todo o snapshot.

A ordenação usa o ID de pedido para que a paginação tenha resultado determinístico. Um relatório já gerado não muda quando outros pedidos são adicionados ou atualizados posteriormente. Pedidos inexistentes não são inventados, e páginas além do fim retornam lista vazia.

Use `MatchingAmount` para somar os valores registrados de **todos** os pedidos
que correspondem aos filtros, não apenas dos itens da página. Uma página fora
do alcance pode estar vazia e ainda assim ter um subtotal diferente de zero.
`TotalAmount` continua sendo o valor geral, calculado na mesma fotografia.

**Limitações:** os totais incluem todos os pedidos, inclusive cancelados, porque refletem o valor registrado nos dados do protótipo; **não representam faturamento recebido**. A aplicação continua sem banco, pagamentos ou integração de vendas reais; a API é apenas local.

## Indicadores financeiros por status de pedido

O novo `OrderFinancials.Summarize(repository)` fornece valores registrados por status, separando os grupos **em andamento** (`PENDING`, `CONFIRMED`, `SHIPPED`), **entregues** e **cancelados**, além da média por pedido e do total registrado. Todas as métricas são calculadas a partir de um único snapshot e devolvidas como estrutura de leitura, com proteção contra overflow de `decimal`. Os testes cobrem pedidos vazios, alteração posterior de status, valores máximos e operações concorrentes.

**Atenção:** pedidos entregues não significam pagamentos liquidados. Estes indicadores são exclusivamente valores do protótipo em memória e não constituem relatório de faturamento real.

## Validação e manutenção

Consulte o [guia técnico de validação](docs/GUIA_DE_VALIDACAO.md) antes de alterar o código: ele reúne os comandos, casos de regressão e limites atuais do projeto.

## Código e roteiro de estudo

Quais invariantes devem permanecer verdadeiras quando duas transições chegam ao mesmo tempo? O [guia de engenharia reversa](docs/ENGENHARIA_REVERSA.md) reúne o mapa dos módulos e uma pergunta técnica baseada no projeto.

## Candidato interno e privacidade

O [guia do candidato 0.2.0](docs/CANDIDATO.md) documenta o ZIP reproduzível,
validação do processo extraído e benchmark. O empacotador rejeita aliases
de fontes, limita cada arquivo a 2 MiB e confere novamente todas as fontes
antes de montar e publicar o destino. O ZIP temporário privado (0600 em POSIX)
é validado por CRC e lista de membros antes da publicação exclusiva por hard link;
falhas removem o temporário sem expor pacote parcial ou sobrescrever o destino.
Não é snapshot atômico: use checkout estável, pasta confiável e sistema de arquivos
com suporte a hard links. `GET /summary/orders` retorna
valores registrados agrupados, sem dados de identificação dos pedidos.
Exige token e usa `Cache-Control: no-store`; não representa receita ou pagamento.
`GET /summary/orders/counts` oferece somente contagens, sem valores; funciona
mesmo quando a soma dos valores registrados excederia o limite decimal.
O relatório não aceita filtros e não modifica os pedidos; contagens pequenas
podem revelar informação por inferência.
A licença autoral continua pendente.
