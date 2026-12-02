# Async, DI and workers
- BackgroundService: loop on stoppingToken, try/catch per iteration, log with context, never swallow exceptions.
- Channel<T> for in-process producer/consumer; bounded capacity (BoundedChannel).
- Don't capture a Scoped service in a Singleton: use IServiceScopeFactory per iteration.
- ConfigureAwait(false) in libraries; a Task fired without await needs an owner and error handling.
- Timeouts with CancellationTokenSource.CreateLinkedTokenSource + CancelAfter.
