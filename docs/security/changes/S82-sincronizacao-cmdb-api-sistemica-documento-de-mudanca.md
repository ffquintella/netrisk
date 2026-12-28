# Documento de Mudança — API sistêmica para a sincronização de um cadastro de ativos (S82, M110)

> Atende: NRM §5.3.1 (Mudanças), §5.4.2 (regras de manutenção). Deve ser concluído **antes** de colocar
> em produção. Este documento **não** registra aprovação: os portões da equipe de segurança (ESI), do DPO
> e do responsável pelo produto estão pendentes. Cada afirmação de segurança abaixo cita o teste ou o
> código que a estabelece. Todos os exemplos são inventados.

## Identificação

| Campo | Valor |
|---|---|
| Sistema | NetRisk — gestão de riscos, vulnerabilidades e incidentes |
| Nível de classificação (1–4) | Nível 4 (confirmado em 2026-10-14; ver documento da 2.41.0) |
| Versões | 2.95.0 (T681) e 2.96.0 (T682, T683), publicadas; **2.98.0** (T684–T694, T596), pendente; adendo **T702** (2026-12-28), ainda sem versão |
| Tag no controle de versão | `v2.95.0`, `v2.96.0`; a da 2.98.0 é pendente — a mudança ainda não foi registrada em commit |
| Data prevista de publicação | Pendente |
| Requisição de mudança (nº) | Pendente — obrigatória em nível 4 a cada versão instalada |
| Especificação | [S82](../../features/systemic-api-cmdb-sync.md), que estende a [S77](../../features/systemic-api-entities-hosts.md); guias: [API sistêmica](../../product-guides/systemic-api.md), [tokens de API](../../product-guides/api-tokens.md#10-a-token-for-a-register-synchronisation) |
| Documento anterior da mesma superfície | [S77](S77-api-sistemica-e-tokens-documento-de-mudanca.md) — tudo o que ele estabelece continua valendo |

## Resumo da mudança

Um coletor externo passa a manter unidades, serviços de TI, aplicações e hosts de um cadastro de ativos em
sincronia com o NetRisk pela API sistêmica, uma vez por dia, de forma idempotente, dentro do escopo do seu
token e **sem exclusão**.

1. **Identidade externa (T681, T682).** Entidades ganham o par `externalProvider`/`externalId`, único
   (índice `utf8mb4_bin`); hosts expõem o par que já tinham. `PUT …/by-external/{provider}/{id}` cria ou
   atualiza; sem `If-Match` sobre um registro existente responde 428 com a ETag atual. O par é gravado uma
   vez e depois é imutável; provedores dos importadores (`JiraAssets`, os *scanners*) são reservados. A
   cadeia MAC → FQDN → nome → IP de hosts responde 409 `host_exists` em vez de adotar um host em silêncio.
2. **Tipos criáveis por token (T683).** `organizationUnit`, `subOrganizationUnit` e `itService`, por
   `tokenCreatable` na configuração de entidades 2.11; `person`, `organization` e classificação nunca
   (até o adendo T702, item 10).
3. **Propriedades graváveis pela configuração (T684, T692).** `tokenWritable` por propriedade, com tipo e
   limite publicados em `GET /Systemic/v1/Entities/Types`; a verificação de inicialização recusa
   propriedade proibida. Aplicações ganham `environment`, `active`, `description`, `url`, `repository`,
   `version`, `origin`, `cloud` e `usesAI`.
4. **Responsáveis e aplicações vinculadas (T685–T687).** `POST`/`DELETE …/Responsible` (1 a 5 pessoas
   existentes, por id) e `…/Applications` (1 a 20), sob o **escopo novo `entities:links`**. As regras saem
   das ferramentas do agente desktop para `SharedServices/DataPolicy/EntityLinkRules`.
5. **Um host com várias aplicações (T688).** `entityIds` sobre `host_application_links`, origem
   `systemic-api`; vínculos manuais e fora do escopo nunca são tocados; a visibilidade do host continua
   pela entidade principal.
6. **Etiquetas de entidade (T689).** Até 10 por entidade, nome em minúsculas de até 64, limite diário de
   etiquetas novas (`systemic_api_max_new_tags_per_day`, 100), filtro `?tag=`.
7. **Campos de host e lote (T690, T691).** `environment` e `owner` em hosts; `POST /Systemic/v1/Batch` com
   até 200 itens, 2 MiB, 60 s, as regras das rotas simples item a item e uma permissão de taxa por lote.
8. **Lista de redes por token (T596).** Até 20 endereços ou faixas; fora delas o token é 401.
9. **Documentação e observação (T693, T694).** Guias do integrador e do operador; observação contra uma
   API em execução, que encontrou e corrigiu uma corrida (ver *Defeitos encontrados na observação*).
10. **Adendo T702 (2026-12-28): pessoas, organizações e níveis de classificação criáveis e editáveis por token.** Por
    decisão explícita do responsável pelo produto, a recusa fixa desses três tipos foi removida do código;
    eles seguem as mesmas regras dos demais (`tokenCreatable`, `tokenWritable`, escopo, permissão, trilha).
    A configuração de entidades passa a 2.13. Por uma segunda decisão do mesmo dia, a recusa de editar uma
    pessoa (403 `entity_protected`) também foi removida, em `PATCH`, `PUT …/by-external`, lote e vínculos. De
    uma pessoa só o nome é gravado, e a leitura continua devolvendo apenas id e nome.

Alterações de esquema, todas aditivas: **versão 140** (colunas e índice único da identidade de entidade),
**141** (`tags_taggees.id`, `tags.created_at`, `idx_tags_created_at`, a configuração do limite diário) e
**142** (`api_tokens.allowed_networks`). `Structure/{n}.sql` reaplicável, `Data/{n}.sql` em transação.

## O que foi alterado e onde

| Arquivo / módulo | Natureza da alteração |
|---|---|
| `src/API/Controllers/Systemic/*` (`SystemicBatchController.cs` novo) | Rotas por identidade externa, responsáveis, aplicações, lote; tipos e detalhes graváveis |
| `src/API/Security/ApiTokenAuthenticationHandler.cs`, `ApiTokenNetworkRefusals.cs` (novo), `RequireApiScopeAttribute.cs` | Lista de redes verificada logo após o segredo (401); escopo `entities:links` |
| `src/API/Tools/EntitiesConfigurationStartupCheck.cs` (novo), `src/API/EntitiesConfiguration.yaml` (2.10 → 2.12; 2.13 no T702) | `tokenCreatable`, `derivedFromParent`, `tokenWritable`, `format: Url`, `singleLine`; a API não inicia com uma configuração recusada |
| `src/API/Controllers/ApiTokensController.cs`, `MyApiTokensController.cs` | `allowedNetworks` na emissão; `PUT …/allowed-networks` |
| `src/ServerServices/Systemic/*` (`SystemicBatchService.cs`, `SystemicEntitiesService.Links.cs`, `.Tags.cs`, `SystemicTags.cs`, `EntityTokenCreationPolicy.cs` novos) | Identidade, cadeia de hosts sob *named lock*, vínculos, etiquetas, lote |
| `src/ServerServices/Services/DALService.cs` | `GetCurrentEntityScopeUncached` — escopo pela árvore lida do banco, usado só ao reler o detentor de um par (T694) |
| `src/ServerServices/Findings/ApiTokensService.cs`, `src/Model/Findings/ApiTokenNetworks.cs` (novo), `ApiTokenScopes.cs`, `ApiTokenScopeCatalog.cs` | Lista de redes; escopo novo |
| `src/ServerServices/Integrations/IssueTrackers/Jira/JiraIntegrationService.AssetRelations.cs` | A importação do Jira deixa de tomar o vínculo de um escritor par (`AssetContextSources.IsPeerOf`) |
| `src/SharedServices/DataPolicy/EntityLinkRules.cs` (novo), `EntityPropertyPolicy.cs` | Regras de vínculo compartilhadas; propriedades graváveis pela configuração |
| `src/DAL/Context/AuditableContext.cs` | `host_application_links.last_seen_at` sozinho deixa de gerar linha na trilha `audit` |
| `src/DAL/Entities/*`, `NRDbContext*.cs`, migrations `SystemicEntityTags` e `ApiTokenAllowedNetworks`, `src/ConsoleClient/DB/{Structure,Data}/{140,141,142}.sql` | Esquema descrito acima |
| `src/GUIClient/Agents/Core/Tools/AgentEntity*.cs`, `Tools/ApiTokens/*`, `Views/ApiTokens/ApiTokenListView.axaml`, `Resources/Localization*.resx`; `src/ClientServices/...` | Ferramentas do agente delegam às regras compartilhadas; lista de redes exibida no detalhe do token |

## Componentes básicos de segurança

| Campo | Valor |
|---|---|
| Algum componente de segurança foi alterado? | **Sim — autenticação (*handler* de token, T596), autorização (escopo novo `entities:links`, escopo de entidade relido do banco, T694) e trilha de auditoria (`AuditableContext`, T688)** |
| Quem solicitou | Responsável pelo produto |
| **Verificação/homologação da equipe de segurança** | **Pendente** (NRM §5.4.2) |

## Superfícies novas e controles de abuso

Cada controle cita o teste que o estabelece (classes em `API.Tests`, `ServerServices.Tests`,
`SharedServices.Tests`, `ConsoleClient.Tests` e, as `…MariaDb…`, `DAL.IntegrationTests`).

| Superfície / abuso | Controle | Evidência |
|---|---|---|
| Tomar um objeto mantido por um importador | Provedores reservados recusados (400 `provider_reserved`); par gravado uma vez, depois 400 `identity_immutable` | `ReservedExternalProvidersTest`, `SystemicExternalIdentityTest`, `SystemicHostExternalIdentityTest` |
| Duplicar ou sequestrar um host por identidade igual | Cadeia só dentro do escopo, 409 `host_exists` com `matchedBy` em vez de adoção; *named lock* por par (5 s → 409 `identity_busy`) | `SystemicHostExternalIdentityTest.TestAHostOutsideTheScopeNeverMatches`, `TestTheChainAnswersHostExistsByTheFirstKeyThatMatches`; `ExternalIdentityLockTest`; `SystemicHostExternalIdentityMariaDbTests.TestConcurrentPutsOfOnePairCreateOneHost`, `TestAHeldNamedLockMakesThePutAnswerBusyAndItsReleaseLetsItThrough` |
| Unicidade do par de entidade | Índice único `utf8mb4_bin`; a corrida de criação responde como a repetição (428 ou 409 com o id visível) | `EntityExternalIdentitySchemaTest`, `SystemicEntityExternalIdentityMariaDbTests`, `SystemicEntityUpsertRaceTest`, `EntityScopeUncachedTest` |
| Criar pessoa, organização ou classificação; editar pessoa | **Permitido desde o T702**, pelas regras gerais: só com `tokenCreatable`, `entities:write`, `asset` e `entities_manage`; pai dentro do escopo e permitido pelo tipo; organização só com escopo global; só as propriedades graváveis (`email`, telefone, `sensitive` e `isMainOrganization` recusados); `If-Match` na edição; pessoa fora do escopo é 404; criação e edição registradas na trilha | `SystemicEntityTokenCreationTest.TestAPersonAnOrganizationAndAClassificationLevelAreCreated`, `TestAPropertyThatIsNotTokenWritableIsRefused`, `TestAnOrganizationNeedsGlobalScopeAndNoParent`, `TestAPersonIsEditedByIdLikeAnyOtherEntity`, `TestARepeatedPutOfAPersonUpdatesItLikeAnyOtherEntity`, `TestAnEditOfAPersonRefusesAPropertyThatIsNotTokenWritable`, `TestAPersonOutsideTheScopeIsNotEdited`; `SystemicBatchTest.TestAPersonIsCreatedAndEditedInABatch`; `ApiTokenScopeConfinementTest.TestAnEntitiesReaderTokenWritesNothing`; `EntityTokenCreationConfigurationTest` |
| Gravar criticidade, exposição à internet, classificação, contato de pessoa ou segredo | `tokenWritable` recusado nesses nomes; a API não inicia com a configuração recusada | `EntitiesConfigurationTokenWritableTest.TestTokenWritableOnAForbiddenPropertyIsRefused`, `TestAPersonsPropertiesFollowTheSameRules`; `EntitiesConfigurationStartupCheckTest`; `EntityPropertyPolicyTokenWritableTest`; `SystemicEntityTokenWritableTest` |
| Campos de URL (`javascript:`, credencial embutida) | `ExternalUrlPolicy`, só `http`/`https`, sem `UserInfo`, limite de tamanho | `SystemicApplicationDescriptiveFieldsTest.TestAUrlOutsideHttpAndHttpsIsRefused`, `TestAUrlCarryingAUserOrPasswordIsRefused`, `TestAUrlWithWhiteSpaceOrControlCharactersIsRefused` |
| Vincular pessoas ou alcançar entidades fora do escopo por vínculo | Escopo separado `entities:links`; só ids de pessoas dentro do escopo; 1–5 e total 5; vínculo fora do escopo mantido e oculto | `ApiTokenScopeConfinementTest.TestOnlyTheLinkScopeReachesTheLinkRoutes`, `ApiTokenScopeInventoryTest`, `SystemicEntityLinksTest.TestEachPersonMustBeAPersonInsideTheScope`, `TestTheSixthResponsibleIsRefusedAsLimitExceeded`, `EntityLinkRulesTest`, `AgentEntityLinkRulesDelegationTest`, `SystemicEntityLinksMariaDbTests` |
| Vínculos de host mudando a visibilidade | Visibilidade pela entidade principal; vínculo manual nunca removido nem tomado | `SystemicHostEntityLinksTest.TestAHostWhosePrimaryIsOutsideTheScopeStaysNotFoundWhateverItLinks`, `TestAManualLinkIsNeitherRemovedNorClaimedByAToken`, `TestALinkOutsideTheScopeIsKeptAndHidden`; `SystemicHostEntityLinksMariaDbTests`; `JiraAssetsExposureAndRelationsInMemoryTest` |
| Poluir a tabela compartilhada `tags` | Padrão de nome, 10 por entidade, limite diário (desde o T702 valem também para pessoa, cujas etiquetas são gravadas e nunca devolvidas) | `SystemicEntityTagsTest.TestATagListHoldsAtMostTen`, `TestATagOutsideThePatternOrAMalformedListIsRefused`, `TestAPersonsTagsAreWrittenAndStillReadEmpty`; `SystemicEntityTagsSchemaTest`; `SystemicEntityTagsMariaDbTests`; `EntityTagDeletionTest` |
| Sobrescrever o que a importação do Jira mantém | 409 `field_owned_by_import` em `environment`/`owner` de um host da importação | `SystemicHostContextFieldsTest.TestAFieldTheImportOwnsIsNotChanged` |
| Escrita em massa | Lote ≤ 200 itens, 2 MiB, 60 s; escopos de escrita em E; cada item reverificado (403 `scope_missing` sozinho); sem dado retido na resposta | `SystemicBatchServiceTest`, `SystemicBatchTest.TestAnItemWhoseScopeTheTokenLacksIs403ScopeMissingAlone`, `TestTheAnswerNeverCarriesWithheldOrOutOfScopeData`, `SystemicBatchMariaDbTests` |
| Atribuição das escritas | Trilha `<login> via api token <keyId>`, um registro por item do lote | `AgentAttributionTest.TestATokenRequestIsRecordedViaItsKeyId`, `SystemicBatchTest.TestEachWrittenItemIsAuditedUnderTheTokensActorAndNoOtherIs` |
| Token usado de outra rede | 401 antes de qualquer uso; `X-Forwarded-For` forjado ignorado; recusa não gasta a cota; lista não revelada | `ApiTokenNetworksTest`, `ApiTokensServiceAllowedNetworksTest`, `ApiTokenAllowedNetworksTest.TestASpoofedForwardedForFromAnUntrustedPeerIsIgnored`, `TestRefusedRequestsDoNotSpendTheTokensBudget`, `ApiTokenAllowedNetworksControllerTest`, `ApiTokenAllowedNetworksSchemaTest`, `ApiTokenAllowedNetworksMariaDbTests`, `ApiTokenAuthenticationHandlerTest` |
| Toda ação nova anotada | `[Authorize]`/permissão e `[RequireApiScope]` | `ControllerAuthorizationInventoryTest`, `ApiTokenScopeInventoryTest`, `ApiTokenScopeCatalogTest`, `SystemicWhoamiControllerTest` |
| Trilha com `last_seen_at` | Confirmar um vínculo não gera linha; o hash do token continua fora | `AuditableContextTest` |

**Pendente de aprovação humana (não pode ser fechado aqui, nem presumido aprovado):**

- **ESI** — o mecanismo de integração (o token de sincronização, inclusive o uso opcional da lista de
  redes e a ressalva do proxy, T696); o escopo novo `entities:links`; o endpoint de lote; a lista de
  provedores reservados; a revisão da alteração do *handler* de autenticação (T596) e da `AuditableContext`
  (T688); a verificação de segurança antes da produção.
- **DPO** — a **criação e a edição de pessoas** (possíveis desde o T702) e a atribuição de responsáveis a partir de um
  cadastro externo, e qualquer dado de pessoa que ele traga; o campo `owner` de host, texto livre que pode nomear uma pessoa. O integrador mantém a regra de
  responsáveis **desabilitada** até a decisão.
- **Responsável pelo produto** — S82 Q3, ampliar a visibilidade de hosts pelos vínculos de aplicação
  (hoje só pela entidade principal). Se ampliada, volta à ESI como mudança de autorização.

## Riscos residuais e não conformidades abertas

Registrados para decisão, não corrigidos em silêncio:

1. **Corridas não serializadas.** O limite diário de etiquetas novas é **brando**: escritores concorrentes
   podem ultrapassá-lo em até 10 etiquetas por requisição (verificação e inserção não serializadas), e as
   etiquetas criadas por uma requisição cuja gravação da entidade depois falha permanecem (órfãs) e contam
   contra o limite. Dois escritores adicionando a mesma etiqueta à mesma entidade no mesmo instante: o
   perdedor recebe 412 `precondition_failed` (como um `If-Match` vencido), não mais 500 (`tag_taggee_unique`); duas gravações de
   pares diferentes num host, passando juntas pelo `If-Match`, não são serializadas (lacuna da S77). Em T694,
   oito `PATCH` simultâneos com a mesma etiqueta nova em oito entidades deram 8 × 200 e uma só etiqueta;
   o caso de dois escritores na **mesma** entidade não foi observado.
2. **`owner` de host pode nomear uma pessoa** (T690) — dado pessoal vindo de um cadastro externo; DPO.
3. **Componente de auditoria alterado** (T688): `last_seen_at` sozinho deixou de gerar linha em `audit`.
   Reduz ruído (também a linha por vínculo confirmado da importação do Jira), mas muda o que a trilha
   registra; ESI. `AuditableContext` também não registra os valores quando um lado é nulo (T697).
4. **Handler de autenticação alterado** (T596); ESI.
5. **Atrás de um proxy reverso** a API vê o endereço do proxy; a lista de redes não distingue os clientes
   até a configuração explícita de proxies confiáveis (T696).
6. **Importação do Jira e vínculo sistêmico.** Um `PATCH` do token que substitui `entityIds` remove apenas
   os vínculos `systemic-api` que ele próprio gravou; nunca um vínculo `cmdb` nem `manual` (correção de
   revisão, `SystemicHostEntityLinksTest`), de modo que dois cadastros que discordam de um vínculo não o
   alternam mais a cada dia. A importação do Jira e a do Vision One ainda sobrescrevem `hosts.external_*` num host que casam
   (T682); o token ainda sobrescreve os outros campos de host que a importação grava (T690).
7. **ETags mudam uma vez na atualização.** A identidade entra na ETag de entidades e hosts; uma ETag
   guardada antes recebe 412 com a atual. Esperado, documentado no guia.
8. **Várias instâncias da API** (T699): a árvore de entidades fica em cache 30 s por processo; numa
   instância que não fez a escrita, uma entidade recém-criada pode responder 404 ou 403 como pai, alvo de
   vínculo ou principal por até 30 s. O *upsert* não é afetado (relê pelo banco, T694).
9. **Limites em memória, por processo** (S77 item 7): com N instâncias, até N vezes o limite do token.
10. **Trilha de auditoria fora de instância separada e somente-INSERT** (NRM §5.3.1) — lacuna do produto
    inteiro (item 2 da S77).
11. **`POST /Entities` (rota legada) responde 500 a uma propriedade obrigatória ausente** em vez de 400
    (T698, anterior a esta mudança).
12. **A lista de redes do token é higiene, não barreira contra o dono.** O dono não consegue ampliar a lista
    *daquele* token (403 `allowed_networks_widened`), mas quem tem `api_tokens_own` pode emitir para si um
    novo token sem lista; a lista só vale como controle contra um token vazado, salvo se o operador
    restringir a emissão de tokens próprios.
13. **Criação de pessoas, organizações e níveis e edição de pessoas (T702).** Todo token já emitido com `entities:write`, cujo dono
    tenha `asset` e `entities_manage`, passa a criá-los no seu escopo ao instalar a configuração 2.13, e a alterar o
    nome de qualquer pessoa do escopo, inclusive as cadastradas por usuários (o valor anterior fica em `OldValue` e
    na trilha); para impedir, retire do tipo `tokenCreatable` e, para a edição, `tokenWritable` do nome. O nome e o `externalId` de uma pessoa são texto livre, visíveis a todo token
    com `entities:read` no escopo: o integrador deve enviar uma chave opaca, nunca e-mail ou documento (DPO). Um
    nível criado por token não tem a marca `sensitive` e é lido como não sensível até que uma pessoa a defina.

**Regra de bloqueio (NRM §5.3.7).** Nenhuma falha grave ou crítica deste trabalho permanece aberta. A
corrida encontrada em T694 foi corrigida.

## Verificações de segurança

| Verificação | Resultado |
|---|---|
| Testes automatizados | Após a última alteração de código (T694), em 2026-12-22: `dotnet build src/netrisk.sln` sem erro; `API.Tests` 3101 sem falha; `ServerServices.Tests` 7422 com 1 falha intermitente sem relação (`FerroGateMachineIdentityProviderTest.TheCallersCancellationIsACancellationNotAFailure`, tempo esgotado sob carga; a classe passou 3 de 3 vezes ao ser repetida), 1 ignorado; `SharedServices.Tests` 89, `ConsoleClient.Tests` 276, `ClientServices.Tests` 2265 e `GUIClient.Tests` 6942 (2 ignorados) sem falha. Repetidos no mesmo dia, após a documentação: os mesmos totais sem falha, exceto `ServerServices.Tests` com 3 falhas em `RiskCommitteeSecretaryServiceInMemoryTest.TestD6_MinutesFirstByAConflictedSecretaryIsRefused`, um teste que depende da hora (a reunião do teste é `UtcNow` − 1 h e o serviço compara a data; falha na primeira hora após a meia-noite UTC), sem relação com esta mudança. `DAL.IntegrationTests` filtrado nas classes `Systemic*`, `ApiToken*` e `SchemaUpgradeRetry*` (MariaDB): 38 de 38. Testes de UI headless **não executados** (S54 §3) |
| Observação contra API em execução | **Realizada em 2026-12-22 (T694)**, contra uma API local e um MariaDB descartável na versão 142, com dados inventados e um usuário dedicado sem administração; resultados na [S82](../../features/systemic-api-cmdb-sync.md#observed-against-a-running-api-t694). Processos e contêiner encerrados e removidos ao final |
| SAST (CodeQL), `scan-dependencies.sh` | Pendente |
| Testes do adendo T702 (2026-12-28) | `dotnet build src/netrisk.sln` sem erro; `API.Tests` 3277, `ServerServices.Tests` 7829 (1 ignorado), `SharedServices.Tests` 89 e `GUIClient.Tests` 9449 (2 ignorados) sem falha; os testes novos de criação e de edição vistos falhando no código anterior. **Não executados:** `DAL.IntegrationTests` (sem Docker), testes de UI headless (S54 §3) e observação contra uma API em execução |
| Verificação de segurança da equipe de segurança | **Pendente** |

## Defeitos encontrados na observação (T694)

| Defeito | Situação | Teste de regressão (visto falhando antes) |
|---|---|---|
| Vinte `PUT …/by-external` simultâneos de um par novo respondiam 1 × 201, 13 × 428, 5 × 404 `not_found` e 1 × 409 `already_exists` sem id: o perdedor procurava o detentor com o escopo tomado antes de a entidade existir, e o cache da árvore só é invalidado depois do *commit* do vencedor | Corrigido: a criação que perde a corrida relê o detentor e, se ele não está no escopo em cache, o escopo é recalculado pela árvore lida do banco. Depois: 5 rodadas × 20 → 1 × 201 e 19 × 428 cada; só-criação 1 × 201 e 19 × 409 com o id | `SystemicEntityUpsertRaceTest` (3 de 4 falhavam antes; o quarto é o controle fora do escopo), `EntityScopeUncachedTest.TestTheUncachedScopeSeesAnEntityTheCachedTreePredates` (controles: `TestTheUncachedScopeGrantsNothingOutsideTheClaimedSubtree`, `TestAPrincipalWithoutAClaimStaysDenied`) |
| Uma escrita que nomeia uma entidade recém-criada noutra instância (pai, alvo, principal) recebe 403/404 por até 30 s | Aberto, registrado como T699 | — |
| `POST /Entities` (legado) responde 500 a propriedade obrigatória ausente | Aberto, anterior a esta mudança, T698 | — |
| Uma recusa por confinamento num lote registra o aviso 16 vezes | Aberto, baixo, já registrado (T673) | — |

## Autorizações

| Autorização | Responsável | Data | Situação |
|---|---|---|---|
| ESI — mecanismo de integração (token de sincronização, lote, `entities:links`, provedores reservados) | | | Pendente |
| ESI — componentes básicos alterados (*handler* de autenticação T596, escopo relido T694, `AuditableContext` T688) | | | Pendente |
| DPO — responsáveis vindos de cadastro externo; `owner` de host em texto livre | | | Pendente |
| DPO — criação e edição de pessoas por token a partir de cadastro externo (T702) | | | Pendente |
| ESI — pessoas, organizações e níveis de classificação criáveis, e pessoas editáveis, por token (T702) | | | Pendente |
| Responsável pelo produto — S82 Q3 (visibilidade de hosts pelos vínculos) | | | Pendente |
| Homologador de sistemas (TIC) | | | Pendente |
| Coordenador — autorização para produção | | | Pendente |

## Plano de rollback

Reinstalar a tag da versão anterior. As versões 140–142 são aditivas e o código anterior ignora as
colunas novas, mas **o rebaixamento não é suportado**: uma API anterior à 2.98.0 não aplica a lista de
redes (um token restrito passa a ser aceito de qualquer rede — revogue-o antes), não conhece o escopo
`entities:links` (tokens com ele perdem essas rotas) e não lê as etiquetas. Antes de reinstalar, revogue
os tokens de sincronização. Para suspender só a integração, sem rollback: revogue o token, ou desabilite
no coletor as regras afetadas; o limite diário de etiquetas novas pode ir a 0
(`systemic_api_max_new_tags_per_day`).
