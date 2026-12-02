# Go concurrency
- Channel to transfer ownership; mutex to protect state; don't mix them without a reason.
- Channel buffer only with a measured reason; select with ctx.Done() in every blocking loop.
- sync.WaitGroup/errgroup to wait; channel-based semaphore to limit parallelism.
