# Order Service C#

**Navegação** · [Tecnologias](#tecnologias) · [Requisitos e execução](#requisitos-e-execução) · [Regras de negócio](#regras-de-negócio) · [Código e estudo](docs/ENGENHARIA_REVERSA.md)

Projeto educacional de Engenharia de Software em **C# e .NET 8** que modela pedidos com regras de negócio, transições de estado atômicas e testes de concorrência. É uma aplicação de console que usa dados em memória: **não é uma API HTTP, não usa banco de dados e não persiste pedidos entre execuções**.

## Mapa da arquitetura

<!-- mapa-arquitetura: referencia-2026-12-17 -->

A [demonstração de console](Program.cs) usa pedidos em memória. A [classe do repositório](OrderRepository.cs) concentra as operações de estado; as consultas e resumos operam sobre os pedidos retornados. Não há API HTTP nem persistência.

```mermaid
flowchart TD
  subgraph MAPA["Fluxo do projeto"]
    A("Demonstração / resumo JSON<br/>Program.cs")
    B("Modelos e estados<br/>Order.cs")
    C("Operações em memória<br/>OrderRepository.cs")
    D("Consulta e agrupamento<br/>OrderInsights.cs")
    E("Resumo financeiro<br/>OrderFinancials.cs")
    A -->|"cadastra e muda estado em"| C
    C -->|"armazena pedidos do modelo"| B
    A -->|"usa consulta de"| D
    D -->|"lê uma visão de"| C
    E -->|"lê uma visão de"| C
  end
  classDef card fill:#f1f3ff,stroke:#8b80ad,color:#222440
  classDef output fill:#e6f4ea,stroke:#82a993,color:#20362b
  class A,B,C,D card
  class E output
  style MAPA fill:#e4e8fb,stroke:#9b8cba,color:#232642
```

## Tecnologias

- C# / .NET 8 e records imutáveis
- xUnit para testes automatizados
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

## Regras de negócio

O `OrderRepository` oferece:

- `AddOrder(Order)`: valida ID, cliente, total maior que zero e status conhecido; normaliza espaços e o status para maiúsculas; rejeita IDs duplicados.
- `GetOrderById(string)`: busca por ID; retorna `null` para ID ausente ou vazio.
- `GetAllOrders()`: devolve um snapshot somente de leitura, independente das alterações posteriores.
- `UpdateOrderStatus(string orderId, string nextStatus)`: altera o status atomicamente ou rejeita transições inválidas. Aceita diferenças de caixa e espaços nas extremidades; repetir o status atual é idempotente.
- `UpdateOrderStatus(orderId, nextStatus, expectedStatus)`: use o estado que foi lido antes da operação. Se ele já mudou, recebe `InvalidOperationException` sem alterar o pedido. A comparação e a mudança ocorrem juntas na mesma instância em memória.

O cadastro remove espaços nas extremidades do ID e do nome. Se ainda restarem
caracteres de controle ou separadores de linha, rejeita a inclusão sem criar
histórico. Acentos e espaços comuns internos continuam aceitos. Veja a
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

**Não há** banco, autenticação, eventos de integração, auditoria persistente, transações distribuídas ou coordenação entre múltiplas instâncias. O mecanismo não é pronto para produção e o exemplo não realiza cobranças, remessas ou entregas reais.

## Testes

```bash
dotnet test tests/OrderService.Tests/OrderService.Tests.csproj --configuration Release
```

A suíte verifica inclusão, leitura, validação, IDs duplicados, normalização, concorrência de criação, transições permitidas e proibidas, estados terminais, idempotência, atomicidade de atualizações concorrentes e snapshots imutáveis.

O workflow `.github/workflows/ci.yml` executa build e testes em pull requests. Também verifica vulnerabilidades de dependências NuGet.

## Próximas etapas

- Separar regras de negócio em uma camada de serviço e repositório persistente.
- Persistir histórico de status e avaliar eventos de integração.
- Expor uma API somente após autenticação, autorização, validação HTTP e testes de integração.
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

**Limitações:** os totais incluem todos os pedidos, inclusive cancelados, porque refletem o valor registrado nos dados do protótipo; **não representam faturamento recebido**. A aplicação continua sem banco, API, pagamentos ou integração de vendas reais.

## Indicadores financeiros por status de pedido

O novo `OrderFinancials.Summarize(repository)` fornece valores registrados por status, separando os grupos **em andamento** (`PENDING`, `CONFIRMED`, `SHIPPED`), **entregues** e **cancelados**, além da média por pedido e do total registrado. Todas as métricas são calculadas a partir de um único snapshot e devolvidas como estrutura de leitura, com proteção contra overflow de `decimal`. Os testes cobrem pedidos vazios, alteração posterior de status, valores máximos e operações concorrentes.

**Atenção:** pedidos entregues não significam pagamentos liquidados. Estes indicadores são exclusivamente valores do protótipo em memória e não constituem relatório de faturamento real.

## Validação e manutenção

Consulte o [guia técnico de validação](docs/GUIA_DE_VALIDACAO.md) antes de alterar o código: ele reúne os comandos, casos de regressão e limites atuais do projeto.

## Código e roteiro de estudo

Quais invariantes devem permanecer verdadeiras quando duas transições chegam ao mesmo tempo? O [guia de engenharia reversa](docs/ENGENHARIA_REVERSA.md) reúne o mapa dos módulos e uma pergunta técnica baseada no projeto.
