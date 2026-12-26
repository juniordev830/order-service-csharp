# Campos de identificação do pedido em uma única linha

Identificadores e nomes aparecem no relatório e na demonstração do console. Um cadastro inválido não deve incluir controles ou separadores de linha nesses campos.

## Critérios de aceitação

- Antes de retirar espaços das pontas, o cadastro rejeita controles, separadores Unicode de linha ou parágrafo e unidades substitutas UTF-16 isoladas no ID, nome ou status. Uma transição aplica a mesma validação ao ID, estado esperado e próximo estado; não modifica pedido nem histórico se recusada.
- As mutações limitam ID a 80, nome a 200 e status a 32 unidades UTF-16 no texto bruto, incluindo espaços nas extremidades e pares substitutos contados como duas unidades. Os limites são compartilhados com HTTP; o ID da rota permanece ASCII. Valores exatamente no limite são aceitos se válidos.
- A rejeição não cria pedido, índice nem evento de histórico. Acentos, emojis válidos, espaços comuns internos, normalização existente e estados válidos não mudam.
- A regra vale para mutações em memória (biblioteca e HTTP); não há dados reais ou integração externa.
