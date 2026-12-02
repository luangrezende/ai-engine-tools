---
name: rag
description: "RAG and knowledge bases - chunking, embeddings, vector database, hybrid search, reranking, thresholds, memory and retrieval evaluation. Use when building or debugging RAG."
---

# rag

Essentials:
- Evaluate retrieval separately from generation (recall@k, MRR) with questions and expected sources.
- Chunk by document structure (headings), with small overlap and metadata.
- Hybrid BM25 + vector with RRF usually beats vector alone; reranker for a small top-k.
- Similarity threshold to answer that there is no source.
- Embedding prefixes/instructions per model (e.g. search_query/search_document).
