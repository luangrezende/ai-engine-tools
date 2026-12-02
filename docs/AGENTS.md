# Agents

50 agents in 11 plugins (`aet agent list`). Each agent file defines responsibility, when to use it, scope, method, input,
output, acceptance criteria, tools (reviewers are read-only) and a model alias (haiku, sonnet or opus).

| Role | Agents |
|---|---|
| Orchestration | Main session, `framework/policies/routing.json` and the `auto` skill. Subagents do not call subagents. |
| Planning and exploration | Native `Plan` and `Explore` agents. |
| Debugging and review | debugger, final-reviewer (engineering-core) |
| Backend | dotnet-specialist, go-specialist, nodejs-specialist, api-architect, distributed-systems-specialist, performance-engineer |
| Frontend | react-nextjs-specialist, angular-specialist, frontend-engineer, frontend-performance-engineer, windows-desktop-specialist, mobile-engineer |
| Design | ui-designer, ux-researcher, accessibility-reviewer, visual-qa, mobile-ux-specialist |
| Database | database-architect, postgresql-specialist, redis-specialist, data-migration-reviewer |
| Quality | qa-engineer, e2e-test-specialist, regression-reviewer, real-user-simulator |
| Security | security-reviewer, dependency-auditor |
| DevOps | devops-engineer, cloud-architect, observability-specialist, infrastructure-reviewer |
| AI engineering | ai-engineer, rag-specialist, agentic-systems-specialist, local-model-specialist, ai-evaluation-specialist, ai-cost-optimizer |
| Product | product-engineer, conversion-reviewer, technical-writer |
| Hub maintenance | framework-maintainer, project-auditor, dependency-maintainer, release-manager, resource-optimizer, learning-curator, regression-monitor, architecture-governance |

Claude Code Agent Teams are not used: no measured gain at the current volume, and higher context cost.
