using AIEngineTools.Core.Pending;

namespace AIEngineTools.Tests.Unit;

public sealed class PendingListFormatTests
{
    private const string LegacySample = """
        # Pendências

        Itens percebidos fora do escopo.

        ## Painel (2026-11-25)

        - **Várias contas (2026-11-18), o que ficou de fora:** visão somada das contas;
          colunas com 3 ou mais contas quebram em nova linha.
        - **Teste ainda não resolvido em CI:** roda só local. Prioridade P2.
        - **Link quebrado (resolvido em 2026-11-24):** README corrigido.

        ## Resolvidas

        - **Build Release:** passou.
        """;

    [Fact]
    public void Bullet_file_is_read_as_list_without_inventing_priority()
    {
        var doc = PendingDocument.Parse(LegacySample);
        Assert.Equal(PendingFormat.List, doc.Format);
        Assert.Equal(4, doc.Items.Count);
        var open = doc.Open.ToList();
        Assert.Equal(2, open.Count);
        Assert.Equal("Várias contas (2026-11-18), o que ficou de fora", open[0].Title);
        Assert.Equal(PendingDocument.NoPriority, open[0].Priority);
        Assert.Equal("2026-11-18", open[0].Fields["Date"]);
        Assert.Contains("colunas com 3 ou mais", open[0].Fields["Problem"], StringComparison.Ordinal);
        Assert.Equal("P2", open[1].Priority);
        Assert.Equal("Painel (2026-11-25)", open[1].Category);
    }

    [Fact]
    public void Adding_to_a_list_file_appends_in_its_format_and_keeps_every_original_byte()
    {
        var doc = PendingDocument.Parse(LegacySample);
        var change = doc.Add(new PendingEntry("Guard com falso positivo", "P3", "rules.mjs", "bloqueia git branch -d", Evidence: "pedido A-1", Solution: "casar só -D"), new DateOnly(2026, 11, 26));
        Assert.Equal("created", change.Status);
        var rendered = doc.Render();
        const string added = "- **Guard com falso positivo (2026-11-26, P3):** bloqueia git branch -d. Local: `rules.mjs`. Evidência: pedido A-1. Como fechar: casar só -D.";
        Assert.Equal(LegacySample.Replace("\r\n", "\n").TrimEnd() + "\n", rendered.Replace(added + "\n", "", StringComparison.Ordinal));
        Assert.True(rendered.IndexOf(added, StringComparison.Ordinal) < rendered.IndexOf("## Resolvidas", StringComparison.Ordinal));
        var reread = PendingDocument.Parse(rendered);
        Assert.Contains(reread.Open, i => i.Title.StartsWith("Guard com falso positivo", StringComparison.Ordinal) && i.Priority == "P3");
        Assert.Equal("exists", reread.Add(new PendingEntry("guard com falso positivo", "P3", "x", "y"), new DateOnly(2026, 11, 26)).Status);
        Assert.Throws<InvalidOperationException>(() => doc.Resolve("ITEM-001", "evidência", new DateOnly(2026, 11, 26)));
    }

    [Fact]
    public void English_bullet_file_gets_english_labels_when_appended_to()
    {
        var doc = PendingDocument.Parse("# Pending\n\n## Dashboard\n\n- **Slow export (2026-11-18, P2):** takes minutes. Location: `Export.cs`.\n\n## Resolved\n");
        Assert.Equal(PendingFormat.List, doc.Format);
        var open = Assert.Single(doc.Open);
        Assert.Equal("P2", open.Priority);
        doc.Add(new PendingEntry("Guard false positive", "P3", "rules.mjs", "blocks git branch -d", Evidence: "request A-1", Solution: "match only -D"), new DateOnly(2026, 11, 26));
        var rendered = doc.Render();
        Assert.Contains("Location: `rules.mjs`. Evidence: request A-1. How to close: match only -D.", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("Local:", rendered, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolved_mark_after_a_comma_closes_the_item_but_not_resolved_as_a_word_in_the_title()
    {
        var doc = PendingDocument.Parse("""
            # Pendências

            - **Ollama do Docker ocupava a porta (2026-11-26, P1), RESOLVIDO 26/11:** container movido.
            - **Commit do run.cmd (P4), resolvido 26/11 (c9620cc):** feito.
            - **Bug ainda não resolvido no CI (P2):** roda só local.
            """);
        var open = Assert.Single(doc.Open);
        Assert.Equal("P2", open.Priority);
        Assert.Equal(3, doc.Items.Count);
    }

    [Fact]
    public void Heading_per_item_file_reads_each_heading_as_one_item_with_its_bold_fields()
    {
        var doc = PendingDocument.Parse("""
            # Pendências técnicas

            ## PEND-20261115-admin-resolver — "Resolver" de erro já resolvido regrava a versão

            - [ ] Resolver e validar
              - [x] Reproduzir
            - **Tipo:** Bug
            - **Prioridade:** Alta
            - **Local:** `Admin/AdminErrorsEndpoint.cs`
            - **Achado:** regrava `FixedInVersion`.
            - **Critério de conclusão:** testes de erro já resolvido.

            ## PEND-20261116-tabela — Tabela com 13 colunas

            - [x] Resolver e validar
            - **Prioridade:** Baixa
            - **Critério de conclusão (Rede):** cabe em 1024px.
            - **Possível segredo em Factory.cs (2026-11-26, P1):** password-assignment linha 12. Local: `Factory.cs`.
            """);
        Assert.Equal(PendingFormat.List, doc.Format);
        Assert.Equal(3, doc.Items.Count);
        var first = doc.Items[0];
        Assert.Equal("\"Resolver\" de erro já resolvido regrava a versão", first.Title);
        Assert.True(first.IsOpen);
        Assert.Equal("P2", first.Priority);
        Assert.Equal("`Admin/AdminErrorsEndpoint.cs`", first.Local);
        Assert.Equal("regrava `FixedInVersion`.", first.Fields["Problem"]);
        Assert.False(doc.Items[1].IsOpen);
        Assert.Equal("P4", doc.Items[1].Priority);
        Assert.True(doc.Items[2].IsOpen);
        Assert.Equal("P1", doc.Items[2].Priority);
    }

    [Fact]
    public void Framework_and_empty_files_keep_the_framework_format()
    {
        Assert.Equal(PendingFormat.Framework, PendingDocument.Parse(null).Format);
        Assert.Equal(PendingFormat.Framework, PendingDocument.Parse("# Pendências\n\n## Abertas\n\n## Resolvidas\n").Format);
        Assert.Equal(PendingFormat.Framework, PendingDocument.Parse("# Pendências\n\n- **solto**: texto\n\n## Abertas\n").Format);
        var withItem = PendingDocument.Parse("# P\n\n### PEND-001 — x\n- Prioridade: P1\n");
        Assert.Equal(PendingFormat.Framework, withItem.Format);
    }
}
