# Guia de manutenção — Order Service C#

## Escopo confirmado

Biblioteca e demo em console .NET 8, com estados de pedidos em memória, com API HTTP loopback opcional autenticada; sem banco.

## Arquivos principais

`Order.cs`, `OrderRepository.cs`, `OrderFinancials.cs`, `OrderInsights.cs`, `Program.cs`, `OrderHttpApi.cs`, `OrderCommandProcessor.cs` e `tests/OrderService.Tests/`.

## Validar uma alteração

No diretório raiz, usar os comandos adequados ao ambiente: `dotnet restore`, `dotnet build --configuration Release`, `dotnet test` e `dotnet run`.

Registrar o resultado dos testes no PR e conferir se a execução do GitHub Actions corresponde ao commit revisado. Não presumir que a interface ou o serviço é de produção apenas porque o build passou.

## Revisão de casos críticos

Verificar texto bruto inválido (controles nas bordas, separadores de linha/parágrafo, UTF-16 isolado e comprimentos acima de 80/200/32 unidades para ID/nome/status antes da normalização), preservação do catálogo e histórico em recusas, acentos/emojis válidos, transições inválidas, idempotência de mudanças de estado, overflow monetário, isolamento de snapshots e concorrência em inclusão/atualização. Os testes HTTP usam Kestrel real em porta efêmera de loopback, token fictício, requisições concorrentes, dados inválidos, limite de corpo e negação de acesso. Não há acesso à internet.

## Limites e próxima entrega

O catálogo limita a capacidade a 10.000 pedidos, configurável para menos pela
API de objetos. Teste inclusão concorrente de IDs diferentes, rejeição sem
histórico, duplicidade 409 em catálogo cheio, 507 para novo ID e leitura e
transição após saturação. O processo extraído valida o limite padrão.
O teste de pacote verifica fontes sem aliases, identidade, permissões POSIX,
limpeza após falha e preservação de destino existente ou substituído.
Também cobre fonte acima de 2 MiB, exatamente no limite, crescimento
durante leitura e alteração de fonte já coletada antes de abrir a seguinte;
as recusas não publicam ZIP nem reescrevem a origem. Também verifica que o
destino não aparece durante a montagem, alterações detectáveis durante
o estágio são recusadas e o temporário é removido em falha. O modo
--package-only não executa compilação ou HTTP .NET.
Dados em memória desaparecem ao finalizar. Próxima etapa: contratos da camada de persistência e testes de recuperação de falhas antes de ampliar a API para além da demonstração local.

### Checklist para PR

- [ ] A mudança está associada a um comportamento identificável.
- [ ] Foram documentados os casos novos e os limites encontrados.
- [ ] Há teste automatizado quando o módulo comporta execução reproduzível.
- [ ] Exemplos não contêm credenciais ou dados reais.
- [ ] A branch pode ser revisada antes de qualquer merge na principal.

A fila em memória tem testes determinísticos de saturação, cancelamento antes/depois da admissão, erro de domínio sem envenenar o worker, drenagem no encerramento e reinício vazio. O teste HTTP confirma 503 sem mutação quando os 64 lugares estão ocupados.
