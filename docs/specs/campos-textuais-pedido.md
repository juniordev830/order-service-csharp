# Campos de identificação do pedido em uma única linha

Identificadores e nomes aparecem no relatório e na demonstração do console. Um cadastro inválido não deve incluir controles ou separadores de linha nesses campos.

## Critérios de aceitação

- Após retirar espaços das pontas, o cadastro rejeita caracteres de controle e separadores Unicode de linha ou parágrafo no ID ou no nome.
- A rejeição não cria pedido, índice nem evento de histórico. Acentos, espaços comuns internos, normalização existente e estados válidos não mudam.
- A regra vale apenas para o cadastro em memória; não há dados reais ou integração externa.
