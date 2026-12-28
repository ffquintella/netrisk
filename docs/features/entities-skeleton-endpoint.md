# Esqueleto de entidades para a classificação das ferramentas de agente

- Status: **implementado (T674, T676–T679), não liberado para produção.** Em 2026-12-28 o dono do produto adotou os
  valores recomendados de D1–D8 (§7); **a aprovação da equipe de segurança e do DPO continua exigida antes de produção**.
  T675 (índice) e T680 (medição) seguem abertas. O que mudou em relação ao desenho está na §9. Spec S81 (Track 11).
  Base do desenho: árvore de trabalho de 2026-12-22, incluindo o follow-up do T572 (`GetEntitiesAsync` com
  `AsNoTracking`; o `GetByDefinitionFromServerAsync` dele foi removido pela emenda abaixo).
- **Emenda de 2026-12-22 (decisão do dono do produto, S55):** as leituras de agente podem usar o cache do cliente, salvo
  onde houver marca explícita (`AgentFreshRead`); I3, a tabela da §3 e a §6 foram ajustadas. Nada mais aqui foi decidido.
- Escopo: `API`, `ServerServices`, `Model`, `DAL` (índice opcional), `ClientServices`, `SharedServices`,
  `GUIClient/Agents/Core`. Exige os portões da §7 antes de produção. Exemplos são inventados.

## 1. Problema e medição disponível

O piso do T362 (`AgentExclusionPolicy.Floor`) torna a política **sempre ativa**. Então cada passo de ferramenta que
classifica chama `AgentClassificationScope.EntityClassesAsync`: `GET /Entities?propertyLoad=true` (todas as propriedades de
todas as entidades) e, havendo `organizationData`, `GET /DataCatalogue/Records`, que ainda calcula os achados de cada
registro. `search_entities` e `get_entity` baixam o mapa com a política ativa; `get_entity_relationships` **sempre** (não
há leitura de filhos); riscos, achados, hosts, incidentes e avaliações pagam o mesmo via `ClassesOfAsync` (nota do T572).

A decisão lê pouco (I1); o resto trafega e é descartado. Exemplo inventado: 10 000 entidades × 20 propriedades × ~100
bytes ≈ 20 MB só de valores, contra ~60 bytes por entidade (~0,6 MB) no esqueleto de classificação.

**Medição disponível:** nenhuma automatizada — o log `got entities` conta chamadas, não bytes nem tempo; o T572 registra uma
observação pontual (não repetida aqui) e diz que a memória não foi remedida. Medir antes/depois é a T680 (§8), em
homologação com base **mascarada**.

## 2. Requisitos e invariantes de segurança

**I1 — Mesma decisão.** O decisor continua único: `AgentEntityClassifier.Classify` + `AgentExclusionPolicy.Excludes`. O
servidor **nunca interpreta** valores; só seleciona linhas. O classificador lê exatamente
(`SharedServices/DataPolicy/AgentEntityClassifier.cs`, `Own`, `Effective`, `Record`, `SensitiveMark`):

| Fonte | Campo | Regra hoje (fail-closed = todas as classes) |
|---|---|---|
| toda entidade | `Id`, `Parent`, `DefinitionName` | herança: classes próprias ∪ de cada ancestral, caminhando `Parent`; ciclo ou pai fora da lista ⇒ todas |
| toda entidade | todo `securityClassification` (valor cru) | vazio ignorado; `Trim` + `int.TryParse(NumberStyles.None, Invariant)`; id inexistente ou não-`securityClassificationLevel` ⇒ todas |
| nível referido | todo `sensitive` (valor cru) | vazio = falso; `bool.TryParse` falho ⇒ todas; `true` ⇒ `sensitive_classification` |
| `organizationData` | catálogo: `Catalogued`, `PersonalData`, `InvolvesMinors`, `LargeVolume`, `StrategicResearch` | não catalogado, categoria nula/desconhecida ou catálogo ilegível ⇒ todas; marca nula conta como marcada |

As ferramentas leem ainda `name`, `Status` e `Updated` (`AgentReadMap`). Hoje `name` é a primeira linha na ordem do
`Include`, que o EF não garante; o esqueleto fixa "a de menor id", como a API sistêmica.

**I2 — Fail-closed preservado.** Toda falha do esqueleto (exceção, 401/403/5xx, corpo ilegível, `schemaVersion` ≠ 1)
é "lista ilegível" (`_entitiesUnavailable`); catálogo não incluído = `records == null`. Um id que a resposta não permite
responder (§3, `answerable`) nunca é classificado a partir de dados parciais.

**I3 — Cache só onde não há marca de leitura fresca (S55, emenda de 2026-12-22).** Era "nada de cache nem TTL"; o dono
do produto decidiu que as leituras de agente podem usar o cache do cliente, exceto onde marcadas. Cliente: leitura sem
marca pode vir do `IMemoryCacheService` (a mesma lista de 60 minutos do mapa, limpa a cada login e sessão expirada);
leitura marcada (`AgentFreshRead.Edit`, `AgentFreshRead.AfterApproval`: preparo de edição e verificações após a aprovação)
vai ao servidor, só com o coalescimento `ShareNext` por agente do T572. Servidor: continua lendo a árvore na hora, sem
`DalService.GetEntityTree` (tem TTL) e com `Cache-Control: no-store` — senão a leitura marcada deixaria de ser fresca.

**I4 — Contagem antes do filtro (S55, T362 "Behaviour").** `search_entities` classifica o mapa inteiro antes de aplicar
`type`/`query`, para que `withheld_classified_items` não dependa do filtro (`TestASearchCountDoesNotDependOnWhatAWithheldItemSays`).
Por isso o esqueleto **não** oferece filtro por tipo ou nome: um filtro no servidor faria a contagem testar o filtro.

**I5 — Escopo de entidade.** O mapa não é escopado: `Entity` não é `IEntityScoped` nem tem `HasQueryFilter`
(`NRDbContext.EntityScope.cs`); `DalService.LoadEntityTree` e `EntitiesController.GetOne` o dizem. O esqueleto tem **a
mesma audiência e o mesmo conjunto de `ListAll`** e não chama `ApplyEntityScope`: mais largo vazaria; mais estreito faria
ancestrais e níveis faltarem ("todas as classes", divergência). Teste de paridade na §5; escopar o mapa é a D3.

**I6 — Autorização.** A ação herda `[Authorize(Policy = "RequireValidUser")]` da classe, como `ListAll`, e por isso
`ControllerAuthorizationInventoryTest` passa sem lista nova. Leva `[RequireApiScope]` **sem escopos** (fechada a tokens:
o uso é a sessão do desktop; integrações usam `/Systemic/v1`). As marcas do catálogo só vão para quem a política nomeada
`RequireDataCatalogueRead` admite, avaliada por `IAuthorizationService` (a mesma política de `GET /DataCatalogue/Records`,
sem cópia da regra); senão `catalogueIncluded = false`, equivalente ao 403 de hoje.

**I7 — Minimização.** Para o mesmo chamador, o esqueleto é subconjunto estrito de `ListAll` + `/DataCatalogue/Records`.
Nenhum outro tipo de propriedade sai, nunca; `sensitive` só em linhas de nível; `name`/`status`/`updatedAt` só com
`fields=summary`; nenhum nome ou valor em log (só modo, campos e contagens).

**I8 — Entrada limitada.** `ids`: até 100 inteiros > 0; `children` só com `ids`; `fields` ∈ {`classification`,
`summary`}. Qualquer outro valor: 400 `{ error, message }`.

## 3. Contrato proposto

`GET /Entities/Skeleton` — um endpoint serve os três tools e o escopo de classificação. O desktop chama a mesma ação por
`GET /Entities/Skeleton/v1`, e o fallback depende disso (§9, item 1).

| Parâmetro | Tipo | Efeito |
|---|---|---|
| `ids` | lista separada por vírgula, ≤ 100 | ausente = **modo completo** (todas as entidades); presente = **modo fecho** |
| `children` | bool, padrão `false` | no modo fecho, inclui os filhos diretos de cada id |
| `fields` | `classification` (padrão) \| `summary` | `summary` acrescenta `name`, `status`, `updatedAt` |

Modo fecho: linhas = sementes ∪ filhos (se pedido) ∪ **todos os ancestrais** de cada uma ∪ **os níveis** referidos por
qualquer `securityClassification` dessas linhas. `answerable` lista sementes, filhos e ancestrais — as linhas cuja classe o
cliente pode calcular exatamente; níveis entram só como contexto. Modo completo: `answerable = null` (todas).

```text
EntitySkeletonDto { int schemaVersion = 1; bool catalogueIncluded; List<int>? answerable; List<EntitySkeletonRow> rows }
EntitySkeletonRow { int id; int? parentId; string type;            // definition_name
                    List<string>? classification;                   // valores crus de securityClassification, por id da propriedade
                    List<string>? sensitive;                        // só se type == securityClassificationLevel
                    EntitySkeletonCatalogue? catalogue;             // só se type == organizationData e catalogueIncluded
                    string? name; string? status; DateTime? updatedAt }  // só com fields=summary; name = a de menor id
EntitySkeletonCatalogue { bool catalogued; PersonalDataCategory? personalData; bool? involvesMinors;
                          bool? largeVolume; bool? strategicResearch } // nulos quando não catalogado, como DataRecordSummaryDto
```

- **Respostas:** 200; 400 (I8); 401; 403; 500 sem corpo próprio, como o resto do controller. **Nunca 404**: id inexistente só não aparece; 404 em
  `/Entities/Skeleton/v1` = servidor antigo (fallback, §4).
- **Ordem** por `id`. **Sem paginação:** a herança precisa da árvore num só snapshot; tamanho linear em N ou no fecho.
  **Versão:** `schemaVersion`, campos só aditivos; outra versão = ilegível (I2). Valores crus sem truncar (D6).

| Tool | Chamadas (política ativa) | Política inativa |
|---|---|---|
| `search_entities` | completo, `summary`; classifica tudo, depois `type`/`query`, ordena por id, pagina (I4) | igual, sem classificar |
| `get_entity` | `GET /Entities/{id}` (detalhe) **e depois** fecho `ids=id,<alvos de EntityReferenceProperties>`; > 100 ids ⇒ modo completo | o mapa do cache (emenda S55; era "só o detalhe", T572) |
| `get_entity_relationships` | fecho `ids=id&children=true&fields=summary` | igual |
| escopo de outros tools | completo, `classification`, uma vez por passo | não carrega nada |

## 4. Mudanças por camada

**Model.** Os DTOs da §3 e `EntitySkeletonQuery` em `Model/Entities` — nunca entidades EF (sem ciclos de navegação).

**API.** `EntitiesController.GetSkeleton`: valida I8, avalia `RequireDataCatalogueRead` via `IAuthorizationService`, chama o
serviço, `Cache-Control: no-store`, uma linha de log com modo, campos e contagens; erros `{ error, message }`.

**ServerServices.** `IEntitiesService.GetSkeletonAsync(EntitySkeletonQuery, bool includeCatalogue, CancellationToken)`:

1. Consultas `AsNoTracking` com projeção numa transação de leitura (snapshot InnoDB): árvore, propriedades e catálogo do
   mesmo instante — melhor que hoje, quando mapa e catálogo são dois pedidos HTTP.
2. Árvore estreita: `Entities.Select(e => new { e.Id, e.Parent, e.DefinitionName })`, todas as N linhas; seleção em memória
   (completo = todas; fecho = sementes, filhos, ancestrais, com guarda de ciclo).
3. Propriedades: `EntitiesProperties.Where(tipo ∈ {securityClassification, sensitive[, name]} [&& entidade ∈ fecho])
   .OrderBy(p => p.Id).Select(p => new { p.Entity, p.Type, p.Value })`; fecho acima de ~1 000 ids filtra em memória.
4. Níveis: valores que o **mesmo parse** do classificador aceita e existem na árvore entram como contexto (2.ª rodada do
   passo 3). Divergência de parse só leva a "nível ausente", isto é, a reter — e o teste pega.
5. Catálogo, só se `includeCatalogue`: cinco colunas de `DataCatalogueEntries` dos `organizationData` das linhas (único por
   `entity_id`), sem calcular achados.

**DAL (opcional, decidido por `EXPLAIN`).** `entities_properties` só tem `fk_entity` e o fulltext `idx_value`; nada em
`type`. Índice `idx_entities_properties_type_entity (type, entity)`: `HasIndex` + `./migrationAdd.sh`; `Structure/{n}.sql`
só com `CREATE INDEX IF NOT EXISTS`, sem transação; `Data/{n}.sql` com o insert em `__EFMigrationsHistory` (`ON DUPLICATE
KEY UPDATE`) e o `db_version` na transação; `targetVersion` = próximo livre (hoje 140); passam os três testes de upgrade.

**ClientServices.** `IEntitiesService.GetSkeletonFromServerAsync(EntitySkeletonQuery)`: `RestRequest("/Entities/Skeleton/v1")`,
coalescedor `ShareNext` com chave (consulta, agente) como `_freshReads`; `null` **só** para 404 (rota ausente); 401 descarta o
token; qualquer outra falha lança `RestComunicationException`. Não toca o cache de memória.

**SharedServices / GUIClient.**
- O classificador puro (`AgentDataClass`, `AgentEntityClassifier`) vai para `SharedServices/DataPolicy` (como
  `EntityPropertyPolicy` no S77 D5) sobre `ClassifierNode(Id, Parent, DefinitionName, ClassificationValues,
  SensitiveValues)`, com adaptadores `From(Entity)` e `From(EntitySkeletonRow)`; o catálogo vira `DataRecordSummaryDto` e
  `Record` não muda. Isso permite o teste de equivalência ponta a ponta no servidor (§5).
- `IAgentClassificationSource.SkeletonAsync`; a fonte de produção usa o REST acima e, **só** em 404, cai no caminho atual.
- `AgentClassificationScope`: `EntityClassesAsync` lê o modo completo `classification`; `ReadSkeletonAsync(query)` devolve
  as linhas ao tool e classifica **pela mesma resposta** (padrão `ReadEntitiesAsync`/`ReadsEntitiesFrom`); id fora de
  `answerable` ⇒ carrega o modo completo, nunca responde com dados parciais.
- Tools: os três leem pelo esqueleto (§3); `AgentReadMap` ganha `EntitySummary`/`EntityRef` sobre a linha, com o mesmo
  `Screen` de nome. Tools de edição (`World.ReadAsync`, pessoas, documentos) ficam como estão (follow-up).

## 5. Estratégia de testes

| Teste | Projeto | O que prova |
|---|---|---|
| `EntitySkeletonEquivalenceTest` | ServerServices.Tests | sobre um banco in-memory com todos os casos de I1 (herança em vários níveis, nível `sensitive` true/false/vazio/ilegível/repetido, classificação vazia/ilegível/nível inexistente/não-nível, pai ausente, ciclo, `organizationData` catalogado/não catalogado/marcas nulas) e árvores geradas com semente fixa: classes de cada entidade por `GetEntitiesAsync(null, true)` + `GetRecordsAsync` **iguais** às do modo completo; no modo fecho, iguais para todo id `answerable`; com e sem catálogo |
| mesmo, minimização | ServerServices.Tests | marcadores semeados em outros tipos (`email`, `description`, valor tipo segredo) nunca aparecem no JSON; `sensitive` só em nível; sem `name` em `classification` |
| mesmo, tamanho linear | ServerServices.Tests | bytes(2N) ≈ 2·bytes(N); 50 propriedades extras por entidade não mudam um byte; nenhuma linha aninha outra |
| mesmo, sem cache | ServerServices.Tests | marcar um nível `sensitive` entre duas chamadas: a segunda já reflete |
| `EntitiesSkeletonControllerTest` | API.Tests | inventário passa; token delegado recusado; principal escopado e global recebem o mesmo esqueleto e ele ⊆ `ListAll(propertyLoad=true)`; catálogo incluído exatamente para quem `RequireDataCatalogueRead` admite (tabela de `DataCatalogueAuthorizationTest`); 101 ids, id não numérico e `children` sem `ids` ⇒ 400; id inexistente ⇒ 200 sem a linha |
| `EntitiesRestServiceTest` (casos novos) | ClientServices.Tests | `null` só em 404; 403/500/corpo ilegível lançam; nada lido do cache; `ShareNext` por agente |
| `AgentDataClassExclusionTest`, `AgentEntityTreeReadsTest` | GUIClient.Tests | os casos dos três tools viram `[Theory]` sobre as duas fontes (mapa e esqueleto): mesmos itens, mesmas contagens, mesmos erros; contagem antes do filtro; esqueleto ilegível, `schemaVersion` 2 e `catalogueIncluded=false` retêm; 404 usa o fallback, 403/500 não; id só de contexto nunca classificado por ele; uma leitura por passo |

Teste de comportamento novo falha no código anterior (ex.: `get_entity_relationships` baixa o mapa com a política inativa).
Testes de UI não são rodados (S54 §3).

## 6. Alternativas rejeitadas

- **Cache com TTL.** Rejeitado originalmente (uma reclassificação só valeria ao expirar — vazamento por tempo); **adotado no
  cliente pela emenda de 2026-12-22** como risco aceito, fora dos pontos marcados (I3). ETag/304 no servidor segue fora do
  v1: exigiria um token de mudança confiável sobre entidades, propriedades e catálogo; um token errado é um vazamento.
- **API sistêmica (M90).** Escopada (I5: ancestrais e níveis fora do escopo virariam "todas as classes"), exige `asset`,
  pagina até 200 (vários snapshots), não traz o catálogo e é contrato externo (S77 D5). Reaproveita-se o DTO projetado e a
  regra "nome = primeira linha por id".
- **Projeção no cliente.** O custo é transferir e desserializar; projetar depois não reduz nada (e por entidade é N+1).
- **Classificação no servidor.** A política é por desktop (T362); classes derivadas do catálogo vazariam sem o portão; duas
  implementações divergiriam. É o follow-up "exclusão no servidor" do S55.
- **Filtro por tipo/nome no servidor para `search_entities`.** Quebra I4.

**O que a emenda muda para este endpoint.** Com o cache, o mapa inteiro é baixado uma vez por sessão (e após cada
invalidação), não a cada passo; o esqueleto deixa de ser necessário pela velocidade por chamada e passa a valer pelo tamanho
e memória dessa primeira carga, pelas leituras marcadas e pela minimização (I7) — a T680 mede se ainda compensa.

## 7. Decisões (adotadas em 2026-12-28; equipe de segurança e DPO ainda por aprovar)

**Em 2026-12-28 o dono do produto adotou os valores recomendados abaixo para D1–D8, e o código os segue.** Isso autoriza a
implementação, não a liberação: **a aprovação da equipe de segurança, com o DPO, continua exigida antes de produção**, e
qualquer decisão deles que difira muda o código.

- **D1 Audiência `RequireValidUser`** (paridade com `ListAll`). Rejeitado: permissão de módulo — não reduz exposição e
  reteria tudo para quem só usa riscos.
- **D2 Fechado a tokens** (`[RequireApiScope]` vazio). Rejeitado: aberto como `ListAll` para tokens legados.
- **D3 Mapa não escopado**, herdado. Escopá-lo (S77 Q4) exige herança calculada no servidor — fora deste escopo.
- **D4 Catálogo no esqueleto** sob a mesma política avaliada no servidor: mesma audiência, outro formato.
- **D5 `get_entity` em duas leituras** (detalhe, depois esqueleto; hoje um snapshot). Recomendado aceitar: nessa ordem a
  decisão é de um estado tão ou mais recente que o conteúdo. Rejeitado: `detail=true` (alarga o contrato).
- **D6 Valores crus sem truncar.** Alternativa: valor longo tratado como ilegível (só retém a mais).
- **D7 Fallback em 404** durante descompasso de versões. Rejeitado: reter tudo (agente inútil). **D8 Índice:** janela e
  `EXPLAIN` antes; o v1 funciona sem ele. **Não criado:** não havia MariaDB em que rodar o `EXPLAIN` (T675 aberta).
- Portões, todos **pendentes**: mudança num controle de segurança e verificação de segurança antes de produção.

## 8. Roadmap e changelog sugeridos (texto da proposta; o estado atual está em `ROADMAP.md`)

```markdown
### [M109] Entity classification skeleton for agent tools
> outcome: Agent tools classify entities under the active data-classification policy from a projection of the entity map
> holding only what the classifier reads, with the same withheld items as before and no cache.
> spec: S81
> depends-on: M64

- [ ] T674 Add `GET /Entities/Skeleton`: only what the classifier reads, catalogue marks for catalogue readers, unscoped like the map (S81)
- [ ] T675 Add `idx_entities_properties_type_entity` through an idempotent numbered upgrade if `EXPLAIN` shows the scan (S81)
- [ ] T676 Add `GetSkeletonFromServerAsync` to the REST client with per-agent fresh coalescing and a 404-only fallback (S81)
- [ ] T677 Move the pure entity classifier to SharedServices and classify from the skeleton in the agent classification scope (S81)
- [ ] T678 Read `search_entities`, `get_entity` and `get_entity_relationships` through the skeleton (S81)
- [ ] T679 Prove the skeleton withholds exactly what the whole-map path withholds, server to tool (S81)
- [ ] T680 Measure bytes and server time of both paths on a masked homologation copy and record them (S81)
```

Specs: `| S81 | Entity classification skeleton for agent tools | docs/features/entities-skeleton-endpoint.md |`.
CHANGELOG, `## [Unreleased]`:

```markdown
### Added
- Add `GET /Entities/Skeleton`, which returns only what the agent data-classification reads for each entity, so agent tools stop downloading every property of every entity (T674, T676, S81)
### Changed
- Classify entities for agent tools, and read `search_entities`, `get_entity` and `get_entity_relationships`, through the entity skeleton with the same withheld items as before (T677, T678, T679, S81)
```

## 9. Notas de implementação (2026-12-28)

1. **Um servidor antigo responde 400, não 404, a `/Entities/Skeleton`:** o caminho casa com `GET /Entities/{id}` e o texto
   não vira inteiro. Com a rota do desenho, o fallback de D7 nunca dispararia e o agente ficaria sem entidades. A mesma ação
   atende também `/Entities/Skeleton/v1`, que um servidor antigo não casa e responde 404. Rejeitado: tratar 400 como rota
   ausente, porque 400 também é a resposta a uma consulta inválida. Prova: `EntitiesSkeletonControllerTest`, pelo pipeline real.
2. **Os parâmetros são lidos crus da consulta**, não por binding: `ids=` vazio é 400 (com binding viraria "ausente", isto é, o
   mapa completo) e um `ids` repetido vale inteiro.
3. **Os três tools e a classificação sempre perguntam ao servidor.** O esqueleto não é cacheado, então uma reclassificação
   vale na chamada seguinte também para as leituras sem marca, que a emenda de 2026-12-22 deixava ver com até 60 minutos de
   atraso. O custo é um pedido pequeno por passo no lugar do mapa em cache. Num servidor antigo volta a valer a emenda.
4. **`get_entity` num servidor antigo** responde pelo mapa em cache, nunca com a entidade fresca classificada por um mapa mais
   velho; a leitura por id feita antes é descartada.
5. **Grafia do nome da propriedade:** a collation do MariaDB ignora caixa e espaço final, e o classificador não. O serviço
   procura cada valor pela grafia guardada, então uma linha que só a collation casou não sai
   (`EntitySkeletonMariaDbQueriesTest`).

| Afirmação | Prova |
|---|---|
| Mesmas classes que o mapa inteiro, nos dois modos, com e sem catálogo; nada além do contrato; sem cache | `EntitySkeletonEquivalenceTest` |
| SQL traduzido pelo provedor MariaDB, só as colunas do contrato | `EntitySkeletonMariaDbQueriesTest` (sem banco) |
| Audiência, fechado a tokens, catálogo só para quem o lê, limites da entrada, `no-store` | `EntitiesSkeletonControllerTest` |
| `null` só em 404, uma leitura por agente, nada do cache | `EntitySkeletonRestServiceTest` |
| Mesmos itens, contagens e erros nos três tools, com as duas fontes | `AgentEntitySkeletonReadsTest`, `AgentDataClassExclusionTest` e `AgentDataClassExclusionOnAnOlderServerTest` |

**Não provado:** a transação de leitura num MariaDB real — `EntitySkeletonMariaDbTests` (`DAL.IntegrationTests`) existe e
compila, mas não foi executado, porque exige Docker; ganho em bytes e tempo (T680); nada foi observado num desktop em execução.
