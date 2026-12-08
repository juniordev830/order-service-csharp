# Fotografia da transição de pedido

- `UpdateOrderStatusWithHistory(id, nextStatus, expectedStatus)` usa as mesmas validações e a comparação de estado já existentes, mas devolve o pedido e o histórico resultantes da própria operação, capturados sob o mesmo bloqueio.
- O histórico de leitura não é modificado por transições posteriores. O último evento reflete o estado retornado.
- Se a transição for rejeitada não há alteração; repetir o estado atual, quando o esperado ainda coincide, devolve a fotografia sem registrar outro evento.
- As APIs de consulta e atualização anteriores permanecem iguais. Não é confirmação persistente nem processamento de pedido real.
