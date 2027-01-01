# Engenharia reversa e estudo — Order Service C#

## Objetivo e fluxo

Pedidos em memória com transições de estado concorrentes. OrderRepository concentra operações no estado dos pedidos, incluindo admissão
atômica no catálogo limitado a 10.000 registros por instância. OrderFinancials e OrderInsights produzem visões derivadas para relatórios e consultas. A API HTTP opcional em loopback delega ao mesmo domínio com autenticação por token local; sem persistência ou exposição pública.

**Tecnologias identificadas** · C#, .NET 8.

**Revisão de referência** · `0cd22eecbf69`.

## Mapa do código

| Caminho | Papel de leitura | Símbolos selecionados |
| --- | --- | --- |
| [Order.cs](../Order.cs) | Implementação | `OrderService`, `Order` |
| [OrderFinancials.cs](../OrderFinancials.cs) | Implementação | `OrderService`, `OrderFinancialSnapshot`, `OrderFinancials`, `Summarize` |
| [OrderInsights.cs](../OrderInsights.cs) | Implementação | `OrderService`, `OrderQueryResult`, `OrderInsights`, `Query` |
| [OrderRepository.cs](../OrderRepository.cs) | Implementação | `OrderService`, `OrderRepository`, `AddOrder`, `NormalizeStatus`, `UpdateOrderStatus`, `GetOrderById`, `GetAllOrders` |
| [OrderCommandProcessor.cs](../OrderCommandProcessor.cs) | Fila local limitada | `CreateAsync`, `TransitionAsync`, `StopAsync` |
| [OrderHttpApi.cs](../OrderHttpApi.cs) | Adaptador HTTP local | `Create`, DTOs, endpoints e autenticação |
| [scripts/package_candidate.py](../scripts/package_candidate.py) | Candidato interno | `build`, `read_source`: coleta limitada e rechecagem de metadados antes de criar o ZIP |
| [Program.cs](../Program.cs) | Implementação | `OrderService`, `Program`, `Main` |

## Configuração e referências

Ambiente e dependências: [OrderService.csproj](../OrderService.csproj), [tests/OrderService.Tests/OrderService.Tests.csproj](../tests/OrderService.Tests/OrderService.Tests.csproj).

Referências existentes: [docs/GUIA_DE_VALIDACAO.md](GUIA_DE_VALIDACAO.md).

## Roteiro de estudo e desenvolvimento

1. Comece pelo fluxo descrito acima e localize seus pontos de entrada no mapa. Acompanhe uma entrada válida até a transformação ou a resposta.
2. Abra um teste relacionado ao fluxo e descreva qual regra ele protege. Compare o tratamento esperado para entradas válidas, inválidas e nos limites.
3. Ao adicionar uma regra, determine qual módulo controla o dado e cubra o caso nesse nível. Em seguida, confira o efeito no comando, na API ou na interface de entrada.

**Pergunta de entrevista**

Quais invariantes devem permanecer verdadeiras quando duas transições chegam ao mesmo tempo?

## Testes versionados

Arquivos para começar a leitura dos cenários de teste: [tests/OrderService.Tests/OrderFinancialsTests.cs](../tests/OrderService.Tests/OrderFinancialsTests.cs), [tests/OrderService.Tests/OrderInsightsTests.cs](../tests/OrderService.Tests/OrderInsightsTests.cs), [tests/OrderService.Tests/OrderLifecycleTests.cs](../tests/OrderService.Tests/OrderLifecycleTests.cs), [tests/OrderService.Tests/OrderRepositoryTests.cs](../tests/OrderService.Tests/OrderRepositoryTests.cs).

Os comandos e versões de runtime usados no CI ficam em [.github/workflows/ci.yml](../.github/workflows/ci.yml).

[Voltar ao README](../README.md).
