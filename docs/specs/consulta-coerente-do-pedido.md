# Consultar pedido e histórico no mesmo instante

`GetOrderWithHistory(id)` oferece, numa consulta sob o mesmo lock das transições, uma fotografia do pedido e do seu histórico. O último evento deve ter o mesmo status que o pedido; uma transição concorrente pode aparecer completa ou não aparecer, nunca parcialmente.

O histórico é somente de leitura e a fotografia permanece independente de mutações futuras. O novo método devolve `null` para ID ausente, nulo ou em branco e identifica pedidos com a mesma normalização e comparação ordinal de `GetOrderById`. `GetOrderById`, `GetOrderHistory` e as regras de transição não mudam.

Esta é uma consulta em memória para pedidos fictícios. Não altera persistência, pagamentos, remessas ou a demonstração de console.
