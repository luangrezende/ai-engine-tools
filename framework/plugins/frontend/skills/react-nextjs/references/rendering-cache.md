# Rendering and cache (Next.js)
- Static when possible; dynamic per route when it depends on the user.
- fetch with explicit cache/revalidate; revalidatePath/Tag after a mutation.
- Server actions for mutations with server-side validation.
- Hydration: no Date.now()/random in server render.
