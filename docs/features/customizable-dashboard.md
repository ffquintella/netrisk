# Painel principal personalizável e destaques do índice de risco (S61)

> **Status:** Rascunho com as decisões do product owner de 2026-12-03 incorporadas (§12) · **S61**
>
> **Especificações de que esta depende (autoritativas):**
> [S39 — ICR, Índice Consolidado de Risco](../methodology/icr-indice-consolidado-de-risco.md) para toda
> fórmula, faixa e regra de leitura do índice, e
> [S40 — Visão Geral de Risco Cibernético](risk-overview-dashboard.md) para o painel do ICR, o contrato
> `/RiskIndex` e as regras de escopo, sombra e redação. Esta especificação **não redefine** nada delas:
> onde este texto divergir da S39 ou da S40, valem elas e este texto está errado. As citações têm a
> forma "S40 §n".
>
> **Roadmap:** [ROADMAP.md — Track 10](../../ROADMAP.md), marco M71, tarefas T448–T461.
>
> **Referência visual:** captura do *Cyber Risk Overview* do TrendAI Vision One enviada pelo product
> owner em 2026-12-03 (não incorporada ao repositório): **CYBER RISK INDEX 57,9/100 "Medium risk"**,
> categorias contribuintes (Exposure: Medium, Attack: High, Security Configuration: Medium), tendência
> de cinco meses sobre áreas de faixa, nível de risco por classe de ativo (Devices, Internet-Facing
> Assets, Accounts, Applications, Cloud Assets), *Risk Summary* mensal e *Risk Factors*. É a mesma tela
> que originou a S40 em 2026-10-05.
>
> **Evidência de código:** as referências `arquivo:linha` foram conferidas contra a versão 2.57.1
> (`db_version` 120, `src/ConsoleClient/DB/DatabaseInformation.yaml`). Nada deste documento está
> implementado.

---

## Resumo executivo

O pedido tem três partes: trazer para o NetRisk os índices e a visão do *Cyber Risk Overview* do
Vision One, mostrar os valores mais importantes no painel principal, e deixar cada usuário escolher
quais painéis o painel principal mostra.

1. **A primeira parte já existe em grande medida.** O Track 10 entregou o ICR (0–100, faixas,
   categorias, tendência diária, classes de ativo, drill-down) e o módulo *Visão Geral de Risco
   Cibernético* (M53–M55, M57, M59). O CRI do próprio Vision One, o nível, as categorias e os
   subíndices de grupo de ativos **já são sincronizados e guardados** em `vendor_scores` (T271), mas
   **nenhuma tela os mostra**: `GET /RiskIndex/Indicators` e a faixa "Indicadores de referência" da
   S40 §5.2.4 nunca foram construídos, e a opção que liga essa sincronização (`sync_posture`) só pode
   ser ativada pela API. Esta especificação fecha essas lacunas (§5).
2. **O painel principal não mostra nada disso.** Ele é uma grade fixa 2×2 (riscos no tempo,
   vulnerabilidades, painel de riscos, conformidade de SLA). Esta especificação acrescenta painéis de
   destaque do ICR e dos indicadores de fornecedor (§6.3).
3. **O painel principal passa a ser uma grade de painéis escolhidos pelo usuário**, a partir de um
   catálogo, com o arranjo guardado no servidor por usuário (§6, §7).

O product owner decidiu as seis perguntas em 2026-12-03 (§12). As que mudam comportamento: os
**indicadores de fornecedor são visíveis com o índice em sombra**, sob um alerta de "ainda não
oficial"; as rotas `/Statistics` passam a exigir a **permissão do módulo dono**; há um **arranjo
padrão da organização**, definido por um administrador; e os painéis são **reordenáveis por arrastar**.

---

## 1. Problema e objetivo

### 1.1 O que existe hoje

| Item | Estado | Evidência |
|---|---|---|
| Painel principal | Grade fixa 2×2: "Riscos no tempo" (LiveCharts), `VulnerabilitiesStats`, `RisksStats`, `SlaCompliance`; rodapé "última atualização"; recarga total por um timer de 1 minuto | `src/GUIClient/Views/DashboardView.axaml`, `ViewModels/DashboardViewModel.cs` |
| Acesso ao painel principal | Todo usuário autenticado | `Tools/Navigation/ModuleAccess.cs` (`AvaliableViews.Dashboard => true`) |
| Dados do painel principal | `GET /Statistics/*`, com `[Authorize(Policy = "RequireValidUser")]` na classe e **nenhuma** permissão de módulo por ação | `src/API/Controllers/StatisticsController.cs:21` |
| ICR e módulo *Visão Geral de Risco Cibernético* | Entregues; módulo separado, atrás de `risk_index_view`; índice **não publicado** (T258 abandonada) | ROADMAP Track 10; `RiskIndexController` |
| CRI do Vision One, nível e categorias | Sincronizados para `vendor_scores` (`V1Cri`, categorias em `details`) quando `trendmicro_connections.sync_posture` está ligado (desligado por padrão) | `TrendMicroService.Posture.cs:39-60`; `TrendMicroClient.cs:43` (`/v3.0/asrm/securityPosture`) |
| Subíndice por grupo de ativos, adoção de recursos, intensidade de ataque (alertas do Workbench), CES da Tenable, rating SSC | Guardados (`V1AssetGroup`, `V1SecurityConfig`, `V1AttackIntensity`, `TenableCes`, tabelas SSC) | `DAL/Enums/Tenable.cs:19-34` |
| Leitura desses indicadores | **Não existe**: `GET /RiskIndex/Indicators` não foi construído; a faixa da S40 §5.2.4 também não | notas da T249 e da T271 no ROADMAP |
| Opções de sincronização de postura na tela do Vision One | **Não existem** na GUI (S40 §6.9); só pela API | nota da T271 |
| Preferência por usuário no servidor | **Não existe**. `SavedTableDisplaySetting` é uma entidade sem `DbSet`, sem serviço e sem rota; `settings` é global | `DAL/Entities/SavedTableDisplaySetting.cs`; `NRDbContext.cs:149` |
| Preferência local no cliente | `MutableConfigurationService` (`configuration.db`), chave/valor, não separada por usuário | `ClientServices/Services/MutableConfigurationService.cs:19` |
| *Master Dashboard* | Retirado (T294). `AvaliableViews` valor 1 não é reutilizado | ROADMAP T294 |

### 1.2 Objetivo

1. Mostrar no NetRisk os indicadores do Vision One que a captura exibe — CRI, nível, categorias
   Exposure / Attack / Security Configuration — como **indicadores de referência**, com a data da
   leitura e a sua própria série no tempo, sem misturá-los ao ICR.
2. Levar ao painel principal os valores mais importantes do ICR: manchete, tendência, categorias
   contribuintes e faixa por classe de ativo.
3. Dar a cada usuário o controle de quais painéis o painel principal mostra, em que ordem e em que
   tamanho, com o arranjo acompanhando o usuário entre máquinas.

### 1.3 Escopo negativo

- **Nenhuma fórmula nova.** O painel principal só lê o que a S39 já calcula e o que os fornecedores já
  enviam. Nenhum painel calcula índice, razão ou diferença entre um indicador de fornecedor e o ICR
  (S40 §5.2.4).
- **O ICR continua não sendo entrada de decisão** (S39 §1.3; `IcrIsNotADecisionInputTest`). Os painéis
  só exibem; nenhum ordena fila de trabalho pelo índice.
- **Sem "Compare with other orgs", metas de redução ou "Manage usage"** — excluídos pela S40 §2.2.
- **Sem painéis definidos pelo usuário** (consulta, fórmula ou gráfico livre). O catálogo é fechado e
  definido em código.
- **Sem arranjo padrão por papel.** O arranjo padrão é um só, da organização (§6.5, P-4).
- **Sem painéis vindos de plugin.** O SDK não tem contrato de provedor de painel ou de métrica
  (`libs/netrisk-plugin-sdk/Contracts`); criar um é outra especificação.
- **O módulo *Visão Geral de Risco Cibernético* não muda**, a não ser pela faixa de indicadores de
  referência que a S40 §5.2.4 já previa (§5.3).

---

## 2. Referência: o que a captura mostra e onde isso fica no NetRisk

A S40 §2.1 e §2.2 já mapearam a tela inteira do Vision One para o ICR e registraram o que é
deliberadamente diferente. A tabela abaixo só acrescenta o destino no **painel principal**.

| Elemento da captura | Já existe no NetRisk | Painel do catálogo (§6.3) |
|---|---|---|
| *Cyber Risk Index 57,9/100 "Medium risk"* | ICR inteiro com faixa em texto e forma (S40 §5.2) | `icr.headline` |
| O mesmo número, **do Vision One** | Guardado (`V1Cri`), sem tela | `vendor.v1cri` |
| *Contributing categories* (Exposure, Attack, Security Configuration) | Categorias do ICR: EXP, AME, CTL, mais REG e GOV (S40 §5.4) | `icr.categories` |
| As mesmas categorias, **do Vision One** | Guardadas em `vendor_scores.details` do `V1Cri` | `vendor.v1cri` |
| Tendência sobre áreas de faixa | Tendência do ICR com EWMA e marcadores (S40 §5.3) | `icr.trend` |
| *Devices / Internet-Facing / Accounts / Applications / Cloud* com "Risk level" | Abas de classe com a faixa do nó ∩ classe (S40 §5.5) | `icr.assetclasses` |
| *Risk Summary* mensal por categoria | Resumo mensal (`GET /RiskIndex/MonthlySummary`) | `icr.monthly` |
| *Risk Factors* | Fatores de risco (`GET /RiskIndex/RiskFactors`) | `icr.riskfactors` |
| *Attack Surface* (contagens e visibilidade) | Visibilidade do inventário (`GET /RiskIndex/Inventory`) | `icr.inventory` |

Correspondência aproximada entre as categorias do Vision One e as do ICR, **só para orientar o leitor**
(nenhuma tela as soma ou compara): Exposure ≈ EXP; Attack ≈ AME, lembrando que o AME lê incidentes
registrados e os alertas do Workbench entram só como indicador (S40 §2.2); Security Configuration ≈
CTL.C. REG e GOV não têm equivalente no Vision One.

### 2.1 O que se sabe do CRI do Vision One

Pesquisa de 2026-12-03. As páginas de `docs.trendmicro.com` não abriram na coleta; o que vem delas é
trecho de resultado de busca e está marcado **(trecho)**. O que está marcado **(lido)** foi aberto.

| Fato | Fonte | Uso nesta especificação |
|---|---|---|
| Escala 0–100; faixas Baixo 0–30, Médio 31–69, Alto 70–100 | Comunicado e relatório da Trend **(trecho)**; o corte de 70 confere com o limiar de "em risco" de usuários e dispositivos (KA-0012854, **lido**) | O painel `vendor.v1cri` mostra o **nível que o fornecedor enviou**, nunca um nível recalculado pelas faixas do ICR |
| Valor com uma casa decimal desde a versão 3 do índice (maio de 2025) | Página da versão 3 **(trecho)**; confere com o 57,9 da captura | `vendor.v1cri` mostra uma casa; o ICR continua inteiro (S39 §4.5) |
| Soma ponderada de três categorias (Ataque, Exposição, Configuração de segurança); pesos definidos pelo fornecedor e não publicados | Relatório técnico da Trend **(trecho)** | As categorias do fornecedor aparecem como nível; nenhum peso é exibido nem inferido |
| Recalculado a cada 4 horas no máximo | KA-0015360 e KA-0012854 **(lidos)** | A sincronização de postura é diária (03:00 UTC), então a leitura pode ter até um dia; o painel mostra a data da leitura |
| O algoritmo muda de versão (v2 em 2024-01, v3 em 2025-05, atualização de pontuação em 2026-06) | Páginas de versão **(trecho)** | Uma mudança de modelo do fornecedor é um degrau na série; a anotação desse degrau é a de modelo de fornecedor da S40 §5.3, ainda não construída |
| Rota pública para o índice | **Não confirmada** na pesquisa; o NetRisk já lê `/v3.0/asrm/securityPosture` (`TrendMicroClient.cs:43`), sem conferência contra um tenant real (nota da T271) | §15: verificação observada antes de fechar a T448 |

Não confirmado e, por isso, **não usado**: os pesos por categoria, como o nível por classe de ativo é
derivado, e por quanto tempo um evento conta. O nível por classe de ativo que a captura mostra **não**
é lido do Vision One: o painel `icr.assetclasses` mostra a faixa do ICR por classe.

---

## 3. Estado alvo

O painel principal é uma grade de **painéis**. Cada painel é uma instância de um **tipo** do catálogo
(§6.3), com tamanho e, quando o tipo admite, configuração própria. O usuário entra em **modo de
personalização** para acrescentar, remover, reordenar e redimensionar painéis, e salva. O arranjo é
guardado no servidor, por usuário.

Quem nunca personalizou vê o **arranjo padrão da organização**, se um administrador o definiu, ou o
**arranjo de fábrica** (§6.5): os quatro painéis de hoje e, acima deles, uma linha de destaques do
índice quando o usuário pode ler o índice. Em qualquer dos dois, só entram os painéis cuja permissão o
usuário tem.

---

## 4. Princípios

1. **O arranjo é apresentação, não autorização.** Guardar um painel no arranjo não concede nada: cada
   painel lê as rotas que já existem, com a autorização delas. Perder a permissão transforma o painel
   num cartão "sem acesso"; não há caminho pelo arranjo para ler um dado.
2. **Um painel falho não derruba os outros.** Cada painel tem os seus estados de carga, vazio, erro,
   parcial e sem acesso (§6.6).
3. **Fornecedor e ICR nunca no mesmo eixo.** Um painel de fornecedor mostra a série do fornecedor
   sozinha, com o nome do fornecedor no título e a data da leitura (S40 §5.2.4).
4. **Faixa sempre como texto e forma, nunca só cor** (S39 §4.5; ui-standard §2.6).
5. **O painel principal leva ao módulo dono.** Todo painel do ICR tem um `›` que abre a *Visão Geral de
   Risco Cibernético* no mesmo nó e data; os demais abrem o módulo correspondente, desabilitados com o
   motivo quando falta a permissão (`ModuleAccess`).

---

## 5. Indicadores de referência (fechando as lacunas da S40)

### 5.1 `GET /RiskIndex/Indicators` (T448)

Implementa a rota da S40 §8.2: parâmetros `node` e `date`, resposta
`RiskIndexReferenceIndicatorsDto` (a lista da S40 embrulhada com o estado de publicação), visível só com escopo irrestrito ou no nó da entidade da
conexão — senão **lista vazia**, não 403. Exige `risk_index_view`.

**Sombra (decisão P-1, desvio deliberado da S40 §11.3).** Os indicadores de referência **não** seguem
a regra de sombra: com o índice em `shadow`, quem tem `risk_index_view` lê `Indicators` e
`Indicators/History` normalmente. Eles são leituras do fornecedor, não valores do ICR, e não revelam
nada que o perfil em piloto calcule. Toda resposta dessas duas rotas traz o estado de publicação, e
enquanto ele for `shadow` a GUI mostra, na faixa da §5.3 e em cada painel `vendor.*`, o alerta fixo
**"Leitura do fornecedor — o índice de risco do NetRisk ainda não foi publicado; este valor não é
oficial"** (texto e glifo de alerta, nunca só cor; não dispensável). As demais rotas de valor do
`/RiskIndex`, `Summary` incluída, continuam respondendo `403 risk_index_in_shadow`. A exceção é uma
lista fechada no serviço (`RiskIndexShadowRule`), não uma condição por rota.

O DTO da S40 §8.3 ganha campos, porque `Key, Value, Level, ReadAtUtc, IsStale, ConnectionId` não
bastam para as categorias do Vision One nem para escalas diferentes (CRI 0–100, AES 0–1000, contagem
de alertas sem teto):

```csharp
public record RiskIndexReferenceIndicatorsDto(RiskIndexPublicationState Publication,
    IReadOnlyList<RiskIndexReferenceIndicatorDto> Indicators);

public record RiskIndexReferenceIndicatorDto(string Key, double? Value, double? ScaleMax, string? Level,
    DateTime? ReadAtUtc, bool IsStale, int? ConnectionId, string? ConnectionName, int? EntityId,
    IReadOnlyList<RiskIndexReferenceIndicatorPartDto> Parts);

public record RiskIndexReferenceIndicatorPartDto(string Key, double? Value, string? Level);
```

| `Key` | Origem | `Parts` |
|---|---|---|
| `v1_cri` | `vendor_scores` `V1Cri` (leitura mais recente até `date`) | `exposure`, `attack`, `security_configuration`: nível e, quando o fornecedor envia, valor, lidos de `details` |
| `v1_asset_group` | `V1AssetGroup` cujo `entity_id` é o nó | — (nome do grupo em `ConnectionName` não cabe: vai num `Part` `name`) |
| `v1_security_config` | `V1SecurityConfig` (adoção média, 0–1) | uma parte por recurso (`details`) |
| `v1_attack_intensity` | `V1AttackIntensity` (alertas distintos em 30 dias) | por severidade |
| `tenable_ces` | `TenableCes` | — |
| `ssc_rating` | última nota SecurityScorecard da conexão | uma parte por fator |

Regras:

- **Leitura tolerante de `details`.** O JSON do `V1Cri` é o que o fornecedor enviou
  (`riskCategoryLevel`, `exposureStatus`, `attackStatus`, `securityConfigurationStatus`,
  `TrendMicroClient.cs:355`), e a nota da T271 registra que a forma **não foi conferida contra um
  tenant real**. O leitor aceita as grafias conhecidas, devolve `Parts` vazio quando não reconhece
  nenhuma e **nunca** falha a resposta por isso. Um teste fixa cada grafia aceita.
- `IsStale` segue a janela de frescor da fonte no perfil vigente (`2W` por padrão, S40 §5.2.4).
- Fonte sem conexão configurada não aparece; conexão configurada sem leitura aparece com `Value = null`.
- A resposta **nunca** traz `details` cru, credencial ou URL da conexão.

### 5.2 `GET /RiskIndex/Indicators/History` (T449)

Novo. Parâmetros `key`, `node`, `days` (30, 90 ou 365; outro valor → `400 unsupported_window`),
`connectionId` opcional. Resposta:

```csharp
public record RiskIndexReferenceIndicatorHistoryDto(string Key, double? ScaleMax, int WindowDays,
    RiskIndexPublicationState Publication, IReadOnlyList<RiskIndexReferenceIndicatorPointDto> Points);

public record RiskIndexReferenceIndicatorPointDto(DateOnly Date, double? Value, string? Level, bool IsGap);
```

- `vendor_scores` é constante por partes (linha nova só quando o valor muda; `FirstCapturedAt` e
  `LastCapturedAt` delimitam o trecho). A série diária é a expansão desses trechos; um dia fora de
  todo trecho é `IsGap = true`, nunca interpolado.
- A série começa no dia em que a sincronização de postura foi ligada, a menos que a carga retroativa
  da §5.6 encontre histórico no fornecedor.
- Mesma autorização e mesma regra de sombra da §5.1; fora do escopo, `Points` vazio.

### 5.3 Faixa de referência na *Visão Geral de Risco Cibernético* (T448)

A faixa "Indicadores de referência — fora do ICR" da S40 §5.2.4, sem alteração de regra: cada
indicador com valor, nível, data da leitura e selo "obsoleto". É a mesma leitura da §5.1.

### 5.4 Opções de postura na tela do Vision One (T450)

Os campos da S40 §6.9 que faltam no formulário da conexão Vision One: `sync_posture`,
`sync_attack_surface_objects`, `sync_workbench_alerts` e `sync_custom_tags`, com a nota de que as três
primeiras consomem créditos de *Cyber Risk Exposure Management*. Sem `sync_posture` ligado o painel
`vendor.v1cri` fica vazio para sempre, e hoje só a API liga a opção.

### 5.5 `GET /RiskIndex/Summary` (T451)

Novo, para o painel principal não disparar quatro leituras por recarga. Parâmetros `node` (padrão:
§6.4) e `date` (padrão: último snapshot). Resposta:

```csharp
public record RiskIndexSummaryDto(RiskIndexNodeRef Node, DateOnly SnapshotDate, RiskIndexProvenance Provenance,
    RiskIndexHeadlineDto? Headline, IReadOnlyList<RiskIndexCategoryDto> Categories,
    IReadOnlyList<RiskIndexClassBandDto> AssetClasses, IReadOnlyList<RiskIndexTrendPointDto> Sparkline,
    IReadOnlyList<RiskIndexBandDto> Bands, RiskIndexQualitySummaryDto Quality);

public record RiskIndexClassBandDto(RiskIndexTabGroup TabGroup, int? Displayed, string? BandKey,
    RiskIndexCategoryState State, int VisibleObjects);
```

- É uma **composição** das leituras que `RiskIndexReadService` já faz para `Overview`, `Trend` (90
  dias, sem `TopMovers`) e as abas de classe; não há consulta nem regra própria. Escopo, visão parcial,
  sombra, redação por módulo e cache são os do serviço (S40 §11.3) — um teste por regra prova que a
  composição não as contorna.
- Em visão parcial, `Sparkline` vem vazio (S40 §11.3: parcial não tem tendência).
- Erros: os de `Overview` (`403 org_requires_global_scope`, `403 risk_index_in_shadow`).

### 5.6 Carga retroativa do CRI do Vision One (T461, decisão P-5)

A tarefa tem duas etapas, e a segunda só existe se a primeira encontrar a rota:

1. **Investigação observada.** Contra o tenant real, com a chave da conexão existente: verificar se a
   API pública do Vision One devolve a série histórica do índice (em `securityPosture` ou em outra
   rota de *Cyber Risk Exposure Management*), com que granularidade, por quanto tempo e a que custo em
   créditos. O resultado — rota, forma da resposta e limites, ou "não existe" — é registrado na nota da
   tarefa e nesta seção. A pesquisa documental de 2026-12-03 **não encontrou** essa rota (§2.1).
2. **Carga, se a rota existir.** No molde do histórico do SecurityScorecard (T274): uma opção
   `history_backfill_days` na conexão (0–365), linhas `V1Cri` marcadas como carga retroativa, sem
   sobrescrever um dia que já tem leitura, falha relatada no registro de sincronização e pendente
   para a próxima execução. Se a rota **não** existir, nada é construído e o painel `vendor.v1cri`
   mostra, enquanto houver menos de dois pontos, "série iniciada em ‹data› — o fornecedor não fornece
   histórico".

---

## 6. O painel principal

### 6.1 Leiaute

```
┌ Painel principal ──────────────────────────── última atualização 08:36 · [Personalizar] ┐
│ ┌ ICR ─────────┐ ┌ Tendência do ICR (90 d) ────────────┐ ┌ Vision One — CRI ──────────┐ │
│ │ 58 /100      │ │  ▁▂▂▃▂▂▃▃▂▂▃▄▃▃▂▃▃▄▃▃▃▄▃▃  ●58      │ │ 57,9 /100  ◆ Médio          │ │
│ │ ◆ Médio      │ │                                      │ │ Exposição ◆ Médio           │ │
│ │ sem piso 58  │ │                                      │ │ Ataque ▲ Alto               │ │
│ │ cobertura 81%│ │                                      │ │ Config. de segurança ◆ Médio│ │
│ │            › │ │                                    › │ │ lido em 03/12 08:00         │ │
│ └──────────────┘ └──────────────────────────────────────┘ └─────────────────────────────┘ │
│ ┌ Categorias contribuintes ──────────────┐ ┌ Risco por classe de ativo ────────────────┐ │
│ │ REG 61 ▲ · EXP 57 ◆ · AME 72 ▲ · …   › │ │ Dispositivos ◆ · Internet ◆ · Ident. ◆ … › │ │
│ └────────────────────────────────────────┘ └────────────────────────────────────────────┘ │
│ ┌ Riscos no tempo ───────────────────────┐ ┌ Vulnerabilidades ─────────────────────────┐ │
│ └────────────────────────────────────────┘ └────────────────────────────────────────────┘ │
│ ┌ Painel de riscos ──────────────────────┐ ┌ Conformidade de SLA ──────────────────────┐ │
│ └────────────────────────────────────────┘ └────────────────────────────────────────────┘ │
└───────────────────────────────────────────────────────────────────────────────────────────┘
```

- Grade de **12 colunas**. Cada painel ocupa uma largura (`ColSpan` ∈ {3, 4, 6, 8, 12}) e uma altura
  (`RowSpan` ∈ {1, 2, 3} unidades de linha).
- **Fluxo ordenado, sem coordenadas.** O arranjo é uma lista; os painéis são colocados da esquerda
  para a direita e quebram de linha quando não cabem. Não há posição livre (x, y): isso mantém o
  arranjo válido em qualquer largura de janela e torna a reordenação operável por teclado.
- Abaixo de 1100 px de largura útil a grade passa a 6 colunas e cada `ColSpan` é limitado a 6; abaixo
  de 700 px, uma coluna. O arranjo guardado não muda.
- O conteúdo rola na vertical; nenhum painel rola por dentro, exceto listas (`icr.riskfactors`).

### 6.2 Modo de personalização

`[Personalizar]` (classe de botão da taxonomia ui-standard §4.1) põe o painel em modo de edição:

- Cada painel ganha uma barra com **mover para antes / depois**, **tamanho** (os tamanhos que o tipo
  admite), **configurar** (quando o tipo tem configuração) e **remover**.
- `[Adicionar painel]` abre o catálogo, agrupado por categoria (Índice de risco, Fornecedores, Riscos,
  Vulnerabilidades, Incidentes, Governança e controles), com nome, descrição de uma linha e miniatura.
  Um tipo cuja permissão o usuário não tem aparece **desabilitado com o motivo** ("requer a permissão
  Vulnerabilidades"), nunca oculto. Um tipo de instância única já presente aparece marcado.
- `[Salvar]` grava no servidor; `[Cancelar]` descarta; `[Restaurar padrão]` pede confirmação e apaga o
  arranjo do usuário (`DELETE`, §8.1), voltando ao arranjo padrão.
- **Teclado:** no modo de edição cada painel é um ponto de tabulação; `Alt+←/→` move, `Alt+↑/↓` troca
  o tamanho, `Delete` remove (com desfazer até salvar).
- **Arrastar (T456, decisão P-6):** no modo de edição um painel é arrastado pela barra de título; uma
  marca de inserção mostra onde ele cai na ordem do fluxo, e soltar fora da grade cancela. Arrastar é
  um segundo caminho para a mesma operação "mover" do editor (§9.1), nunca o único: tudo o que ele faz
  os botões e o teclado também fazem (critério 12).
- **Padrão da organização (decisão P-4):** quem tem `configuration` vê ainda `[Salvar como padrão da
  organização]` e `[Remover padrão da organização]`, ambos com confirmação que diz quantos usuários
  sem arranjo próprio serão afetados (§6.5).
- Fechar a janela ou trocar de módulo com alterações não salvas pergunta antes de descartar.
- Durante a edição os painéis **não recarregam** dados.
- Limites: no máximo **24** painéis; no máximo **4** instâncias de um mesmo tipo multi-instância.

### 6.3 Catálogo de painéis (v1)

| Chave | Painel | Fonte | Permissão | Instâncias | Configuração | Tamanho padrão |
|---|---|---|---|---|---|---|
| `icr.headline` | ICR: valor inteiro, faixa (texto e glifo), valor sem piso quando difere, cobertura, qualidade, selos | `/RiskIndex/Summary` | `risk_index_view` | várias | nó | 3×1 |
| `icr.trend` | Tendência do ICR sobre áreas de faixa, com marcadores de descontinuidade | `/RiskIndex/Trend` | `risk_index_view` | várias | nó, janela (30/90/365), série (ICR ou categoria) | 6×1 |
| `icr.categories` | Categorias contribuintes: valor, faixa, peso e pontos | `/RiskIndex/Summary` | `risk_index_view` | várias | nó | 6×1 |
| `icr.assetclasses` | Faixa por classe de ativo (Dispositivos, Internet-facing, Identidades, Aplicações, Nuvem) | `/RiskIndex/Summary` | `risk_index_view` | várias | nó | 6×1 |
| `icr.monthly` | Resumo mensal por categoria | `/RiskIndex/MonthlySummary` | `risk_index_view` | uma | nó, classe | 6×2 |
| `icr.riskfactors` | Principais fatores de risco (volume e pontos) | `/RiskIndex/RiskFactors` | `risk_index_view` | uma | nó, classe | 6×2 |
| `icr.inventory` | Visibilidade do inventário por fonte | `/RiskIndex/Inventory` | `risk_index_view` | uma | nó | 6×1 |
| `icr.quality` | Qualidade dos dados: não atribuídos, criticidade padrão, obsoletos | `/RiskIndex/Quality` | `risk_index_view` | uma | nó | 4×1 |
| `icr.toprisks` | Top Risks (modo pleno) | `/RiskIndex/TopRisks` | `risk_index_view` + `riskmanagement` | uma | nó | 6×2 |
| `icr.governance` | Governança e revisões — indicadores fora do ICR | `/RiskIndex/GovernanceIndicators` | `risk_index_view` | uma | nó | 12×1 |
| `vendor.v1cri` | Vision One: CRI, nível, três categorias, data da leitura e a série do próprio CRI | `/RiskIndex/Indicators`, `/Indicators/History` | `risk_index_view` | uma por conexão | conexão, janela | 4×1 |
| `vendor.indicators` | Demais indicadores de referência: rating SSC, CES Tenable, adoção de recursos, intensidade de ataque | `/RiskIndex/Indicators` | `risk_index_view` | uma | nó | 6×1 |
| `risks.overtime` | Riscos no tempo (painel atual) | `/Statistics/RisksOverTime` | `riskmanagement` | uma | janela | 6×2 |
| `risks.panel` | Painel de riscos (painel atual) | `/Statistics/Risks/Numbers`, `/Risks/TopGroups` | `riskmanagement` | uma | — | 6×2 |
| `vulnerabilities.stats` | Vulnerabilidades (painel atual) | `/Statistics/Vulnerabilities/*` | `vulnerabilities` | uma | — | 6×2 |
| `vulnerabilities.sla` | Conformidade de SLA por severidade (painel atual) | `GET /Vulnerabilities/sla/compliance` | `vulnerabilities` (já exigida hoje) | uma | — | 6×2 |
| `controls.security` | Controles de segurança por framework | `/Statistics/SecurityControls` | `governance` + `riskmanagement` (T458, §10.1) | uma | — | 6×2 |

Regras do catálogo:

- A chave de um tipo é **estável e nunca reutilizada**: renomear um painel muda o rótulo, não a chave.
- Um tipo é uma entrada num registro em código (`DashboardPanelCatalog`), com chave, chaves de recurso
  do nome e da descrição, categoria, permissões exigidas, tamanhos admitidos, tamanho padrão, se é
  multi-instância, o esquema da configuração e a fábrica do view-model. Acrescentar um painel é
  acrescentar uma entrada e a sua view.
- Os painéis `icr.*` e `vendor.*` reutilizam os view-models e controles do módulo
  (`Views/RiskOverview/RiskHeadlineCard`, `RiskTrendChart`, `RiskCategoriesPanel`, …) em **modo
  compacto**; não há segunda implementação de faixa, glifo ou cor de gráfico (`T257`).
- Nenhum painel de fornecedor desenha a série do ICR, e vice-versa.

### 6.4 Configuração de um painel e o nó padrão

- **Nó.** Padrão: a organização, para quem tem escopo global; para um usuário escopado, a entidade do
  seu escopo, se for uma só; se forem várias, o painel abre no estado "escolha a unidade" e a
  configuração lista só os nós que o usuário pode ver (`/RiskIndex/Nodes`). O arranjo guarda o
  identificador do nó; um nó que deixou de existir ou saiu do escopo cai no estado "sem acesso", com a
  ação "escolher outra unidade".
- **Janela** (30/90/365), **série** e **classe**: listas fechadas; valor fora da lista volta ao padrão
  do tipo.
- A configuração é um dicionário pequeno de chaves conhecidas pelo tipo. **Nunca** guarda credencial,
  filtro livre ou texto digitado pelo usuário.

### 6.5 Arranjo padrão

Para um usuário **sem arranjo próprio**, o cliente resolve nesta ordem:

1. **Arranjo padrão da organização** (decisão P-4), se existir (`GET /DashboardLayouts/main/Default`).
2. **Arranjo de fábrica**, função pura das permissões do usuário:
   - se o usuário pode ler o índice (`RiskIndexAccess.CanView`): linha 1 `icr.headline` (3) +
     `icr.trend` (6) + `vendor.v1cri` (3, só se houver conexão Vision One com leitura; senão
     `icr.trend` ocupa 9); linha 2 `icr.categories` (6) + `icr.assetclasses` (6);
   - depois `risks.overtime`, `vulnerabilities.stats`, `risks.panel` e `vulnerabilities.sla` (6×2
     cada) — a grade 2×2 de hoje, na mesma ordem.

Nos dois casos o cliente **retira os painéis cuja permissão o usuário não tem** antes de exibir (um
padrão não mostra cartões "sem acesso"; isso só acontece num arranjo que o próprio usuário salvou).
Se não sobrar nenhum painel, o painel principal mostra o texto de boas-vindas e `[Personalizar]`.

Regras do padrão da organização:

- É **um só**, para a organização inteira — sem variação por papel, unidade ou escopo.
- Um painel com nó configurado guarda `node = org`; para um usuário escopado o cliente o troca pelo nó
  padrão do usuário (§6.4). Um padrão nunca nomeia uma unidade específica: o servidor recusa
  `settings.node` diferente de `org` no padrão (`400 default_layout_node_not_allowed`), para que o
  arranjo não revele a usuários de outra unidade que ela existe.
- Vale só para quem **não** salvou arranjo próprio; nunca sobrescreve o de ninguém. `[Restaurar
  padrão]` do usuário devolve o da organização, se houver.
- Nenhum dos dois padrões é copiado para a linha do usuário: enquanto ele não salvar, acompanha as
  mudanças do padrão, das permissões e da versão do produto.
- Definir ou remover o padrão exige `configuration` e entra na trilha de auditoria (§10).

### 6.6 Estados de um painel

| Estado | Quando | O que mostra |
|---|---|---|
| Carregando | Primeira carga | Esqueleto do painel; o título já visível |
| Dados | — | Conteúdo e, no rodapé, a data do dado (snapshot ou leitura) |
| Vazio | A fonte respondeu sem dados (sem snapshot, conexão sem leitura) | Texto que diz o que falta e, para quem pode, o link de configuração |
| Parcial | Visão parcial do ICR (S40 §11.3) | Conteúdo com o rótulo "parcial — visibilidade restrita"; sem tendência |
| Em sombra | `403 risk_index_in_shadow` (painéis `icr.*`) | "O índice ainda não foi publicado" — sem valor algum |
| Não oficial | Painel `vendor.*` com `Publication = Shadow` (P-1) | O conteúdo, sob o alerta fixo da §5.1 |
| Sem acesso | 403 por permissão ou escopo; nó fora do escopo | O nome do painel, o motivo e "remover do painel" |
| Erro | Falha de rede ou 5xx | Mensagem curta e "tentar de novo"; a última leitura boa **não** é mantida como se fosse atual |
| Tipo desconhecido | Chave que este cliente não conhece (arranjo salvo por versão mais nova) | Cartão "painel indisponível nesta versão"; a entrada é preservada ao salvar |

### 6.7 Recarga

- O timer único de 1 minuto deixa de recarregar tudo. Cada tipo declara a sua cadência:
  - painéis `/Statistics`: 1 minuto, como hoje;
  - painéis `icr.*`: o snapshot é diário, então o painel consulta `GET /RiskIndex/Snapshots/Latest` a
    cada 15 minutos e só relê quando a data muda;
  - painéis `vendor.*`: 15 minutos.
- Só painéis **presentes no arranjo** carregam. Leituras iguais de painéis diferentes (dois painéis no
  mesmo nó lendo `/RiskIndex/Summary`) são uma chamada só, por um cache do painel principal com chave
  (rota, parâmetros) e validade igual à cadência.
- Trocar de módulo pausa os timers; voltar recarrega o que venceu.

---

## 7. Modelo de dados

### 7.1 Tabela `user_dashboard_layouts`

Nasce na convenção do Track 6.

| Coluna | Tipo | Regra |
|---|---|---|
| `id` | `int` AUTO_INCREMENT | PK |
| `user_id` | `int` NOT NULL | FK `fk_user_dashboard_layouts_user_id` → `user(value)`, `ON DELETE CASCADE` |
| `dashboard_key` | `varchar(64)` NOT NULL | `main` nesta entrega; a coluna existe para outros painéis no futuro |
| `schema_version` | `int` NOT NULL | Versão do formato do arranjo (1) |
| `layout` | `longtext` NOT NULL | JSON do arranjo (§7.2), validado pelo servidor |
| `revision` | `int` NOT NULL | Incrementado a cada gravação; controle otimista |
| `created_at` | `datetime` NOT NULL | UTC |
| `updated_at` | `datetime` NULL | UTC |

Índice único `uq_user_dashboard_layouts_user_id_dashboard_key`. Sem `char(n)` em coluna `string`.

Scripts numerados `Structure/121.sql` (`CREATE TABLE IF NOT EXISTS`, sem transação) e `Data/121.sql`
(histórico de migrações com `ON DUPLICATE KEY UPDATE` e o avanço de `db_version` dentro da
transação), e `targetVersion: 121`. O número é o próximo livre **no momento da implementação**.

A entidade `SavedTableDisplaySetting` (sem `DbSet`, sem uso) **não** é reaproveitada: o seu formato
(`View`, `Visibility`, `DisplaySettings`) é de colunas de tabela, não de arranjo, e ela não está no
esquema. Removê-la é uma limpeza à parte, fora desta especificação.

A tabela **não** entra na trilha de auditoria campo a campo: é preferência de apresentação, sem dado de
negócio. Não guarda dado pessoal além do vínculo com o usuário, e é apagada com ele (LGPD: sem
retenção própria).

### 7.1.1 Tabela `dashboard_default_layouts` (decisão P-4)

Tabela própria, e não uma linha de `user_dashboard_layouts` com `user_id` nulo: no MariaDB um índice
único admite vários nulos, então a unicidade do padrão não seria garantida pelo banco.

| Coluna | Tipo | Regra |
|---|---|---|
| `id` | `int` AUTO_INCREMENT | PK |
| `dashboard_key` | `varchar(64)` NOT NULL | Único: `uq_dashboard_default_layouts_dashboard_key` |
| `schema_version` | `int` NOT NULL | 1 |
| `layout` | `longtext` NOT NULL | Mesmo formato e mesma validação da §7.3, mais a regra do nó (§6.5) |
| `revision` | `int` NOT NULL | Controle otimista |
| `updated_by_id` | `int` NULL | FK `fk_dashboard_default_layouts_updated_by_id` → `user(value)`, `ON DELETE SET NULL` |
| `created_at` / `updated_at` | `datetime` | UTC |

Vai nos mesmos scripts numerados da §7.1. Ao contrário do arranjo do usuário, é **configuração** e é
auditada campo a campo (`DashboardDefaultLayout` na allowlist de auditoria).

### 7.2 Formato do arranjo

```json
{
  "schema": 1,
  "panels": [
    { "id": "p1", "type": "icr.headline", "colSpan": 3, "rowSpan": 1, "settings": { "node": "org" } },
    { "id": "p2", "type": "icr.trend",    "colSpan": 6, "rowSpan": 1, "settings": { "node": "org", "windowDays": "90" } }
  ]
}
```

A ordem do vetor é a ordem de exibição. `settings` é um dicionário `string → string`.

### 7.3 Validação no servidor

O servidor **não conhece o catálogo** (ele vive no cliente), então valida forma e limites, não
significado:

| Regra | Recusa |
|---|---|
| Corpo ≤ 32 KiB, JSON válido, `schema` = 1 | `400 layout_invalid` / `400 layout_too_large` / `400 layout_schema_unsupported` |
| 0 a 24 painéis | `400 layout_too_many_panels` |
| `id` único, `^[a-z0-9]{1,16}$` | `400 layout_invalid` |
| `type` `^[a-z0-9]+(\.[a-z0-9_]+){1,3}$`, ≤ 64 caracteres | `400 layout_invalid` |
| `colSpan` ∈ {3, 4, 6, 8, 12}; `rowSpan` ∈ {1, 2, 3} | `400 layout_invalid` |
| `settings`: ≤ 8 chaves, chave `^[a-zA-Z][a-zA-Z0-9]{0,31}$`, valor ≤ 128 caracteres | `400 layout_invalid` |
| Propriedade desconhecida em qualquer nível | `400 layout_invalid` (o servidor regrava o JSON normalizado, nunca o texto recebido) |
| `dashboard_key` ≠ `main` | `404` |

Um `type` que o servidor não reconhece é aceito de propósito: é o que permite a um cliente mais novo
guardar um painel que um cliente mais antigo mostra como "indisponível nesta versão".

---

## 8. Contrato de API

### 8.1 `DashboardLayoutsController` (`/DashboardLayouts`)

Classe com `[Authorize(Policy = "RequireValidUser")]`. O usuário é **sempre** o do token: não há
identificador de usuário na rota, na consulta nem no corpo.

| Rota | Corpo | Resposta | Erros |
|---|---|---|---|
| `GET /DashboardLayouts/{key}` | — | `200 DashboardLayoutDto`; `204` quando o usuário não tem arranjo (o cliente usa o padrão) | `404` chave desconhecida |
| `PUT /DashboardLayouts/{key}` | `DashboardLayoutSaveRequest` | `200 DashboardLayoutDto` (cria ou substitui) | `400` (§7.3), `409 layout_stale` quando `Revision` não é a vigente |
| `DELETE /DashboardLayouts/{key}` | — | `204` (idempotente) | `404` chave desconhecida |

```csharp
public record DashboardLayoutDto(string Key, int Schema, int Revision, DateTime UpdatedAtUtc,
    IReadOnlyList<DashboardPanelDto> Panels);
public record DashboardPanelDto(string Id, string Type, int ColSpan, int RowSpan,
    IReadOnlyDictionary<string, string> Settings);
public record DashboardLayoutSaveRequest(int Schema, int? Revision, IReadOnlyList<DashboardPanelDto> Panels);
```

Padrão da organização (decisão P-4):

| Rota | Autorização | Resposta | Erros |
|---|---|---|---|
| `GET /DashboardLayouts/{key}/Default` | usuário válido | `200 DashboardLayoutDto`; `204` sem padrão | `404` |
| `PUT /DashboardLayouts/{key}/Default` | `[PermissionAuthorize("configuration")]` | `200 DashboardLayoutDto` | `400` (§7.3), `400 default_layout_node_not_allowed`, `409 layout_stale` |
| `DELETE /DashboardLayouts/{key}/Default` | `[PermissionAuthorize("configuration")]` | `204` | `404` |
| `GET /DashboardLayouts/{key}/Default/Reach` | `[PermissionAuthorize("configuration")]` | `{ usersWithoutOwnLayout }` — só a contagem, para a confirmação da §6.2 | `404` |

`Revision` nulo no `PUT` significa "criar"; se já existir arranjo, `409 layout_stale`. Em `409` o
cliente mostra "o painel foi alterado em outra sessão" com **recarregar** ou **sobrescrever**.

**Nomes proibidos.** A T294 retirou o *Master Dashboard* e dois testes fixam a retirada:
`ControllerAuthorizationInventoryTest.TheRetiredMasterDashboardRouteIsGone` (a rota
`GET /Dashboard/Master`) e `GUIClient.Tests/Tools/Navigation/MasterDashboardRetirementTest`, que
varre todo `.cs`, `.axaml`, `.csproj` e `.resx` de `src` e falha se encontrar, como texto,
`IDashboardService`, `DashboardRestService`, `Model.Dashboard`, `MasterDashboardService` ou
`MasterDashboardView`. Por isso: o controlador é `DashboardLayoutsController` na rota
`/DashboardLayouts`; os DTOs ficam no namespace `Model.DashboardLayouts` (**não** `Model.Dashboard`);
o serviço de cliente é `IDashboardLayoutsService` / `DashboardLayoutsRestService`. Esses testes não
são afrouxados por esta especificação.

### 8.2 `/RiskIndex` — acréscimos

`GET /RiskIndex/Indicators` (§5.1), `GET /RiskIndex/Indicators/History` (§5.2) e
`GET /RiskIndex/Summary` (§5.5), todos com `[PermissionAuthorize("risk_index_view")]` e as regras de
escopo do `RiskIndexReadService`. A regra de sombra vale para `Summary`; as duas rotas de indicadores
são a exceção da §5.1.

### 8.3 ClientServices

- `IDashboardLayoutsService` (`GetAsync`, `SaveAsync`, `ResetAsync`) em `ClientServices`, sobre
  `IRestClient`.
- `IRiskIndexService` ganha `GetIndicatorsAsync`, `GetIndicatorHistoryAsync` e `GetSummaryAsync`.
- **Servidor mais antigo:** `404` em `/DashboardLayouts` faz o cliente usar o arranjo padrão e
  desabilitar `[Personalizar]` com o motivo "o servidor não suporta painéis personalizados"; `404` nas
  rotas novas do `/RiskIndex` põe o painel correspondente no estado Vazio com o mesmo motivo.

---

## 9. GUI: implementação

### 9.1 Arquivos

| Arquivo | Papel |
|---|---|
| `Models/Dashboard/DashboardLayout.cs`, `DashboardPanelPlacement.cs` | Arranjo e posição calculada — **sem tipos do Avalonia** |
| `Tools/Dashboard/DashboardPanelCatalog.cs`, `DashboardPanelDescriptor.cs` | Catálogo (chave, permissões, tamanhos, configuração) — sem Avalonia; a fábrica de view-model fica num registro separado |
| `Tools/Dashboard/DashboardFlowLayout.cs` | Empacotamento: lista + número de colunas → linha, coluna e extensão de cada painel — puro |
| `Tools/Dashboard/DefaultDashboardLayout.cs` | Arranjo padrão a partir das permissões — puro |
| `Tools/Dashboard/DashboardLayoutEditor.cs` | Operações de edição (acrescentar, remover, mover, redimensionar, desfazer, limites) — puro |
| `Controls/DashboardGrid.cs` | `Panel` do Avalonia que aplica `DashboardFlowLayout` |
| `Views/DashboardView.axaml`, `ViewModels/DashboardViewModel.cs` | Hospedeiro dos painéis, modo de personalização, cache e cadência |
| `Views/Dashboard/DashboardPanelHost.axaml`, `DashboardPanelPicker.axaml` | Moldura do painel (título, estados, barra de edição) e catálogo |
| `Views/Dashboard/Panels/*.axaml`, `ViewModels/Dashboard/Panels/*ViewModel.cs` | Um par por tipo; os `icr.*` embrulham os controles de `Views/RiskOverview` |

`GUIClient.Tests` não referencia `GUIClient`: os arquivos puros acima são compilados nele por
`<Compile Include>`, e por isso não podem tocar em tipo do Avalonia.

### 9.2 Padrão de UI

- Nenhuma cor em linha: classes em `Styles/WindowStyles.axaml`; as cores de gráfico vêm do helper de
  paleta da T257.
- Todo texto em `Str*` de view-model, com a chave nas **três** `Resources/Localization*.resx` — nome e
  descrição de cada tipo do catálogo (`DashboardPanel_‹chave›_Name` / `_Description`), estados, motivos
  de desabilitação e mensagens de erro (`layout_stale`, `layout_too_many_panels`, …).
- Todo `Button` com classe da taxonomia §4.1. `./build.sh LintUi` em zero.
- Nome acessível em cada painel e em cada botão da barra de edição; foco visível; a ordem de
  tabulação é a ordem do arranjo.

### 9.3 Migração do painel atual

Os quatro painéis de hoje viram tipos do catálogo sem mudança visual: o conteúdo de cada quadrante
passa para `Views/Dashboard/Panels`, dentro da moldura comum. `StrWelcome` e o rodapé "última
atualização" ficam no cabeçalho do painel principal.

---

## 10. Segurança e autorização

Aplica a norma NRM e o guia G-002 e as convenções do Track 7; onde as duas valem, a mais
estrita.

| Regra | Implementação | Teste |
|---|---|---|
| O arranjo só é lido e gravado pelo próprio usuário (sem IDOR) | O serviço resolve o usuário do token; nenhuma rota aceita identificador de usuário | `DashboardLayoutsControllerTest`: dois usuários, cada um lê e grava só o seu; `DashboardLayoutsServiceTest` |
| Toda ação anotada | `[Authorize(Policy = "RequireValidUser")]` na classe | `ControllerAuthorizationInventoryTest` |
| O arranjo não concede leitura | Painel com tipo cuja permissão o usuário não tem: a rota de dados responde 403 e o painel mostra "sem acesso" | `API.Tests`: usuário sem `risk_index_view` com `icr.headline` gravado recebe 403 em `/RiskIndex/Summary` |
| Entrada validada no servidor, com limites | §7.3; o JSON é desserializado para o tipo e regravado normalizado | `DashboardLayoutValidatorTest` — um caso por linha da §7.3 |
| `Summary`, `Indicators` e `Indicators/History` não contornam escopo nem redação; `Summary` não contorna a sombra | Composição sobre `RiskIndexReadService` | `RiskIndexReadServiceTest`: usuário escopado, usuário em sombra sem `risk_index_approve` (403 em `Summary`), usuário sem a permissão do módulo dono — um caso por rota nova |
| A exceção de sombra vale **só** para os indicadores de referência (P-1) | Lista fechada em `RiskIndexShadowRule`; a resposta leva o estado de publicação | `RiskIndexShadowRuleTest`: em `shadow`, com `risk_index_view` e sem `risk_index_approve`, `Indicators` e `Indicators/History` respondem 200 com `Publication = Shadow`, e **cada** outra ação de valor do `RiskIndexController` continua 403 (o teste enumera as ações por reflexão, para que uma rota nova nasça fechada); sem `risk_index_view`, 403 em todas |
| O alerta "não oficial" não pode faltar em sombra | View-model do painel e da faixa derivam o alerta de `Publication` | `GUIClient.Tests`: `Publication = Shadow` → alerta presente e não dispensável; `Published` → ausente |
| O padrão da organização só é escrito por quem tem `configuration`, e é auditado | `[PermissionAuthorize("configuration")]` em `PUT`/`DELETE`/`Reach`; `DashboardDefaultLayout` na auditoria | `DashboardLayoutsControllerTest` (usuário comum: 403 nas três; lê o padrão com 200); teste da trilha de auditoria |
| O padrão da organização não revela unidades | `400 default_layout_node_not_allowed` para `settings.node ≠ org` | `DashboardLayoutValidatorTest` |
| `/Statistics` exige a permissão do módulo dono (P-3) | §10.1 | `StatisticsControllerAuthorizationTest`: por ação, sem a permissão → 403, com → 200, Admin → 200 |
| Indicadores de tenant só com escopo irrestrito ou no nó da conexão | Serviço (S40 §11.3) | idem, com leitura semeada em outra entidade |
| Nenhuma credencial ou `details` cru na resposta | DTO fechado (§5.1) | Teste que serializa a resposta e procura a chave de API semeada e a URL da conexão |
| O ICR não vira entrada de decisão | Os painéis só leem `/RiskIndex` | `IcrIsNotADecisionInputTest` continua verde, sem acréscimo à lista de exceções |
| Registro (*log*) | Gravação e restauração do arranjo registradas em nível informativo com id do usuário e contagem de painéis; nunca o conteúdo | Teste com sink capturador |

### 10.1 Permissão de módulo em `/Statistics` (T458, decisão P-3: restringir)

**Defeito existente.** As ações de `StatisticsController` exigem só usuário válido
(`StatisticsController.cs:21`), sem `[PermissionAuthorize]`: um usuário sem `riskmanagement` ou
`vulnerabilities` lê os totais de riscos e de vulnerabilidades. A T458 corrige, com um teste por ação
que falha no código atual.

| Ações | Permissão |
|---|---|
| `Vulnerabilities`, `Vulnerabilities/Distribution`, `/VerifiedPercentage`, `/Numbers`, `/NumbersByStatus`, `/NumbersByTime`, `/Sources`, `VulnerabilitiesSeverityByImport` | `vulnerabilities` |
| `RisksOverTime`, `RisksVsCosts`, `RisksImpactVsProbability`, `Risks/Numbers`, `Risks/Top`, `Risks/TopGroups`, `Risks/TopEntities` | `riskmanagement` |
| `EntitiesRiskValues` | `riskmanagement` |
| `SecurityControls` | `governance` **e** `riskmanagement` (decidido na T458; ver abaixo) |
| `GET /Statistics` (raiz) | `riskmanagement` **e** `vulnerabilities` **e** `governance` (decidido na T458; ver abaixo) |

**Decisões da T458.**

- **`SecurityControls` → `governance` + `riskmanagement`.** Nenhum controlador tinha permissão para
  controles, e não há tela de controles no cliente atual. A permissão existente mais próxima é
  `governance` ("acesso ao menu Governança"): todas as permissões de escrita de frameworks e controles
  (`add_new_frameworks`, `modify_controls`, …) se descrevem como operações desse menu, e nenhuma outra
  permissão de módulo nomeia controles. Mas a resposta traz, por controle, a soma das pontuações dos
  riscos abertos (`TotalRisk`) — dado do registro de riscos, que `Risks/Numbers` já protege com
  `riskmanagement`. Pela regra da raiz (dados de vários módulos → a mais restritiva), exigem-se as duas,
  como `icr.toprisks` já exige `risk_index_view` + `riskmanagement`. Alternativa rejeitada: só
  `governance`, que deixaria quem não lê riscos somar riscos por controle.
- **Raiz → as três.** Devolve só a lista fixa de nomes de estatísticas de três módulos, sem número
  algum; nenhum cliente a chama. Como os três módulos não se contêm, "a mais restritiva" é a conjunção.
- Constantes em `StatisticsController` (`RisksPermission`, `VulnerabilitiesPermission`,
  `ControlsPermission`); o mapa exato por ação e o 403 observado no middleware de autorização estão em
  `API.Tests/Security/StatisticsControllerAuthorizationTest`.

**Escopo de entidade — constatado na T458.** As estatísticas **respeitam** o escopo: todos os métodos
de `StatisticsService` e `GetSecurityControls` leem pelos filtros de consulta do modelo (`Risk`,
`Vulnerability`, `Mitigation`, `RiskChainLink`) e nenhum os contorna. Estabelecido por
`ServerServices.Tests/Security/StatisticsEntityScopeTest` (um caso por método, usuário escopado à
unidade A contra o mesmo dado na unidade B, e o usuário sem atribuição) e, para `SecurityControls`,
por `StatisticsControllerAuthorizationTest`. Ressalva: o mapa de entidades não tem escopo de leitura,
então `EntitiesRiskValues` ainda lista as unidades fora do escopo, com a soma só dos riscos visíveis
(zero); a tabela de entidades não tem filtro de escopo em `NRDbContext.EntityScope`.

- O papel Admin passa, como em todo `[PermissionAuthorize]`.
- **Escopo de entidade.** Não foi verificado se `StatisticsService` filtra por escopo. A tarefa começa
  por um teste que estabelece isso com um usuário escopado e objetos semeados fora do escopo; se os
  totais incluírem o que o usuário não vê, a correção entra na mesma tarefa e o teste fica como
  regressão. A nota da tarefa registra o que foi encontrado.
- **Mudança visível.** Um usuário sem `riskmanagement` deixa de ver "Riscos no tempo" e "Painel de
  riscos"; um sem `vulnerabilities`, "Vulnerabilidades". O arranjo padrão já omite o painel sem
  permissão (§6.5), então ninguém vê um cartão de erro por causa desta mudança. Entra no CHANGELOG em
  `Security`.
- **Cliente antigo contra servidor novo:** o painel 2×2 fixo de uma versão anterior recebe 403 nesses
  quadrantes. A T458 confere que essa versão mostra o quadrante vazio, e não um erro que derrube a
  tela; se derrubar, a restrição só é ligada junto com a versão que traz a T454.
  - **Conferido na T458: a versão anterior derruba.** `StatisticsRestService` levantava o 403 como erro
    de servidor. A leitura síncrona das fontes de vulnerabilidades (`VulnerabilityImportSourcesViewModel`)
    roda dentro do evento `AuthenticationSucceeded`: para um usuário sem `vulnerabilities`, a exceção
    interrompe os assinantes seguintes (as telas declaradas depois do painel em `MainWindow.axaml`) e
    sobe ao comando de login, que não a trata. A falha de `Risks/Numbers` também deixava sem carga o
    painel de SLA e sem o temporizador de recarga.
  - **Correção e ordem.** O cliente desta versão devolve o 403 como valor vazio, sem descartar a sessão
    (`ClientServices.Tests/Services/StatisticsRestServiceForbiddenTest`: cada leitura, nos dois modos do
    cliente REST; um 500 continua sendo erro). Basta que ele saia **na mesma versão** que a restrição,
    sem esperar a T454: um desktop Release mais antigo que o servidor não chega ao login —
    `MainWindow.LoadCheckAsync` exige antes a atualização (`SystemRestService.IsServerVersionNewer`).
    Ficam expostos o build Debug, que não confere versão, e a plataforma aposentada (macOS Intel,
    T341), que segue com o cliente instalado. Sem chave de configuração: desligar a restrição
    reabriria o defeito para todos para poupar esses dois casos.

---

## 11. Plano de testes

Os testes fazem parte de cada tarefa. `GUIClient.UiTests` **não** é executado no ciclo de
desenvolvimento (S54): os testes de UI cobertos são atualizados para compilar e rodam só no portão de
versão.

| Projeto | Cobertura |
|---|---|
| `ServerServices.Tests` | `DashboardLayoutsServiceTest` (criar, substituir, `layout_stale`, restaurar, isolamento entre usuários); `DashboardLayoutValidatorTest` (§7.3); indicadores: leitura mais recente até a data, obsolescência, cada grafia aceita de `details`, `details` irreconhecível → `Parts` vazio; histórico: expansão dos trechos, lacuna, janela inválida; `Summary`: igualdade com `Overview`/`Trend`/classes para o mesmo nó e data, e os casos de escopo, sombra e redação |
| `API.Tests` | `DashboardLayoutsControllerTest` (200/204/400/403/404/409 por rota, incluídas as do padrão da organização); `StatisticsControllerAuthorizationTest` (§10.1); acréscimos a `RiskIndexControllerTest`; `ControllerAuthorizationInventoryTest` |
| `ClientServices.Tests` | `DashboardLayoutsRestServiceTest`, incluindo `404` de servidor antigo → arranjo padrão; os três métodos novos de `IRiskIndexService` |
| `GUIClient.Tests` | `DashboardFlowLayoutTest` (quebra de linha, 12/6/1 colunas, `ColSpan` limitado); `DefaultDashboardLayoutTest` (sem `risk_index_view`, com `riskmanagement` e `vulnerabilities` → exatamente os quatro painéis de hoje, na ordem; com → linha de destaques; sem conexão Vision One → sem `vendor.v1cri`; sem `riskmanagement` → sem os dois painéis de riscos; padrão da organização presente → prevalece sobre o de fábrica, filtrado pelas permissões, com `node = org` trocado pelo nó do usuário escopado; nenhum painel permitido → vazio); `DashboardLayoutEditorTest` (limites de 24 e de 4, mover nas bordas, mover para um índice arbitrário — a operação que o arrastar usa —, desfazer, tipo de instância única); `DashboardPanelCatalogTest` (chaves únicas e no formato da §7.3, toda chave com nome e descrição nas três `.resx`, toda permissão citada existe); preservação de tipo desconhecido ao salvar |
| `ConsoleClient.Tests`, `DAL.IntegrationTests` | `SchemaUpgradeIdempotenceTest` e `SchemaUpgradeRetryTests` com a versão nova; `StringColumnTypeGuardTest` |
| `Packaging.Tests` | `UiStandardLinterTest` em zero com as views novas |

---

## 12. Decisões do product owner (2026-12-03)

| # | Pergunta | Decisão | Onde está |
|---|---|---|---|
| P-1 | O índice está em sombra: os painéis esperam a publicação? | **Os indicadores de fornecedor ficam visíveis em sombra**, com um alerta de que o índice ainda não é oficial nem foi publicado. Os painéis do ICR continuam fechados em sombra | §5.1, §6.6, §10 |
| P-2 | Quem vê os destaques do índice no painel principal? | **Só quem tem `risk_index_view`.** Nenhuma permissão muda | §6.3, §6.5 |
| P-3 | Restringir `/Statistics` à permissão do módulo dono? | **Restringir** | §10.1, T458 |
| P-4 | Arranjo padrão definido por um administrador? | **Sim, um arranjo padrão da organização** | §6.2, §6.5, §7.1.1, §8.1, T460 |
| P-5 | Investigar a carga retroativa do CRI do Vision One? | **Sim** | §5.6, T461 |
| P-6 | Reordenar painéis por arrastar? | **Sim** | §6.2, T456 |

A decisão P-1 é um **desvio deliberado da S40** (§5.2.4 e §11.3 dela punham os indicadores de tenant
sob a regra de sombra) e está registrada na tabela de emendas da S40.

**Interpretação a confirmar.** A resposta à P-1 foi lida como: a exceção vale para quem **já tem**
`risk_index_view` (coerente com a P-2), e só para as leituras de fornecedor — a manchete, a tendência
e as categorias do ICR continuam invisíveis em sombra para quem não é do comitê. Se a intenção era
também mostrar os painéis do ICR em sombra com o mesmo alerta, a §5.5 e a §6.6 mudam.

---

## 13. Critérios de aceitação

1. Sem padrão da organização, um usuário sem `risk_index_view`, com `riskmanagement` e
   `vulnerabilities`, que nunca personalizou vê os quatro painéis de hoje, na mesma ordem e com o
   mesmo conteúdo.
2. Um usuário com `risk_index_view`, índice publicado e escopo global vê, no arranjo padrão, a
   manchete do ICR com o mesmo valor inteiro, faixa e valor sem piso que a *Visão Geral de Risco
   Cibernético* mostra para o mesmo nó e data.
3. Com `sync_posture` ligado e uma leitura feita, `vendor.v1cri` mostra o valor, o nível e as três
   categorias que o Vision One enviou e a data da leitura; a faixa da S40 §5.2.4 mostra o mesmo valor.
4. Nenhum painel desenha um indicador de fornecedor e o ICR no mesmo gráfico.
5. Acrescentar, remover, mover e redimensionar painéis e salvar persiste; abrir o cliente em outra
   máquina com o mesmo usuário mostra o mesmo arranjo.
6. `[Restaurar padrão]` devolve o arranjo padrão e apaga a linha do usuário.
7. Um usuário não consegue ler nem gravar o arranjo de outro por nenhuma rota.
8. Um arranjo com um painel cuja permissão o usuário perdeu abre com esse painel em "sem acesso" e os
   demais funcionando.
9. Uma falha de rede num painel não impede os outros de carregar.
10. Dois salvamentos concorrentes: o segundo recebe `409 layout_stale` e o usuário escolhe recarregar
    ou sobrescrever.
11. Um arranjo inválido (§7.3) é recusado com o código da regra, e nada é gravado.
12. Todas as operações do modo de personalização são executáveis só com o teclado.
13. `./build.sh LintUi` e os testes de `.resx` e de classes de estilo passam em zero.
14. Contra um servidor sem `/DashboardLayouts`, o cliente mostra o arranjo de fábrica e desabilita
    `[Personalizar]` com o motivo.
15. Com o índice em sombra, um usuário com `risk_index_view` e sem `risk_index_approve` vê
    `vendor.v1cri` com o valor do fornecedor **e** o alerta "não oficial", e vê os painéis `icr.*` no
    estado "em sombra", sem valor algum.
16. Publicado o índice, o alerta some sem que o usuário faça nada.
17. Um usuário sem `riskmanagement` recebe 403 em cada rota de riscos de `/Statistics`, e o seu
    arranjo padrão não traz os painéis de riscos; o mesmo para `vulnerabilities`.
18. Um administrador salva o padrão da organização; um usuário sem arranjo próprio passa a vê-lo,
    sem os painéis que não pode ler; um usuário com arranjo próprio não é afetado.
19. Um usuário sem `configuration` não consegue gravar nem remover o padrão da organização.
20. Arrastar um painel para outra posição produz a mesma ordem que movê-lo com os botões, e soltar
    fora da grade não altera nada.

---

## 14. Plano de implementação

| Ordem | Tarefa | Seções | Depende de |
|---|---|---|---|
| 1 | T448 `GET /RiskIndex/Indicators` e a faixa de referência | §5.1, §5.3 | — |
| 1 | T449 `GET /RiskIndex/Indicators/History` | §5.2 | T448 |
| 1 | T450 Opções de postura na tela do Vision One | §5.4 | — |
| 1 | T451 `GET /RiskIndex/Summary` | §5.5 | — |
| 1 | T452 Tabela `user_dashboard_layouts` e `/DashboardLayouts` | §7, §8.1 | — |
| 2 | T453 Modelo de arranjo, catálogo, empacotamento, arranjo padrão e editor (lógica pura) | §6.1–§6.5, §9.1 | — |
| 3 | T454 Painel principal como hospedeiro de painéis; migração dos quatro painéis | §6.6, §6.7, §9.3 | T453 |
| 4 | T455 Modo de personalização e persistência | §6.2, §8.3 | T452, T454 |
| 5 | T456 Reordenar por arrastar | §6.2 | T455 |
| 5 | T457 Painéis do ICR | §6.3 | T451, T454 |
| 5 | T459 Painéis de fornecedor e de controles | §6.3 | T448, T449, T454 |
| 5 | T460 Arranjo padrão da organização | §6.2, §6.5, §7.1.1, §8.1 | T452, T455 |
| 1 | T458 Permissão de módulo em `/Statistics` | §10.1 | ver a nota de cliente antigo (§10.1) |
| 1 | T461 Carga retroativa do CRI: investigação e, se houver rota, carga | §5.6 | T448 |

As tarefas de ordem 1 e a T453 são independentes entre si. O servidor (T448–T452) e a lógica pura
(T453) podem andar em paralelo; a GUI vem depois, em sequência, porque T454–T457, T459 e T460 editam
os mesmos arquivos.

---

## 15. Riscos e decisões

| Risco ou decisão | Tratamento |
|---|---|
| A forma de `securityPosture` nunca foi conferida contra um tenant real (nota da T271) | Leitura tolerante (§5.1) e uma verificação observada contra o tenant da organização antes de fechar a T448, registrada na nota da tarefa |
| Em sombra, os painéis do ICR ficam invisíveis para quase todos | Decisão P-1: os de fornecedor aparecem, com alerta; o estado "em sombra" dos painéis do ICR é explícito, não um cartão vazio |
| A exceção de sombra pode vazar para outras rotas | Lista fechada e teste por reflexão sobre todas as ações de valor (§10) |
| Restringir `/Statistics` esvazia o painel de quem não tem os módulos | O arranjo padrão omite o que o usuário não pode ler (§6.5); a ordem de ativação com cliente antigo é conferida na T458 |
| O padrão da organização pode ser lido como concessão de acesso | Não é: é filtrado por permissão no cliente e cada rota de dados continua decidindo (§4, §6.5) |
| A API do Vision One pode não ter histórico do índice | T461 começa pela investigação observada; sem rota, nada é construído e o painel diz por quê (§5.6) |
| Catálogo no cliente, validação de forma no servidor | Decisão: evita acoplar versão de servidor e de cliente por painel; o custo é o servidor aceitar um `type` que nenhum cliente conhece, que é inofensivo (§7.3) |
| Fluxo ordenado em vez de posição livre | Decisão: arranjo sempre válido em qualquer largura e operável por teclado; perde-se o posicionamento arbitrário |
| Arranjo no servidor em vez de `configuration.db` local | Decisão: o arranjo acompanha o usuário; o arquivo local não é separado por usuário e é texto puro (T370) |
| Muitos painéis abertos multiplicam leituras | Cache por (rota, parâmetros), cadência por tipo e `/RiskIndex/Summary` (§6.7) |
| Painéis do ICR reutilizados em modo compacto podem divergir do módulo | Um só controle por conceito, com uma propriedade de densidade; critério de aceitação 2 |

---

## 16. Fontes

- S39 e S40 (acima) e as notas das tarefas T249, T251–T257, T270–T276 e T294 no ROADMAP.
- Captura do *Cyber Risk Overview* do TrendAI Vision One, 2026-12-03.
- Trend, base de conhecimento (lidos em 2026-12-03):
  <https://success.trendmicro.com/en-US/solution/KA-0015360>,
  <https://success.trendmicro.com/en-US/solution/KA-0012854>.
- Trend, documentação (só trecho de busca):
  <https://docs.trendmicro.com/en-us/documentation/article/trend-vision-one-risk-index-overview>,
  <https://docs.trendmicro.com/en-us/documentation/article/trend-vision-one-cyber-risk-index-version-3>,
  <https://www.trendmicro.com/content/dam/trendmicro/global/en/core/docs/report/rpt-risk-score-explained.pdf>.
- Comparáveis: Microsoft Defender, *Exposure score*
  (<https://learn.microsoft.com/en-us/defender-vulnerability-management/tvm-exposure-score>); Tenable
  One, AES e CES
  (<https://docs.tenable.com/tenableone/scoring-explained/Content/ScoringExplained/Overview.htm>).
- Código: `src/GUIClient/Views/DashboardView.axaml`, `src/API/Controllers/StatisticsController.cs`,
  `src/API/Controllers/RiskIndexController.cs`, `src/Model/RiskIndex/RiskIndexDtos.cs`,
  `src/ServerServices/Integrations/TrendMicro/TrendMicroService.Posture.cs`,
  `src/DAL/Entities/VendorScore.cs`, `src/DAL/Enums/Tenable.cs`.
