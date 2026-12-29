# Documento de Mudança — Mover uma entidade pela API sistêmica (T719, S82 D10)

> Atende: NRM §5.3.1 (Mudanças), §5.4.2 (regras de manutenção). Deve ser concluído **antes** de colocar
> em produção. Este documento **não** registra aprovação: os portões da equipe de segurança (ESI), do DPO,
> da DCI e do CSI estão **pendentes**. Cada afirmação de segurança abaixo cita o teste ou o código que a
> estabelece. Todos os exemplos são inventados.

## Identificação

| Campo | Valor |
|---|---|
| Sistema | NetRisk — gestão de riscos, vulnerabilidades e incidentes |
| Nível de classificação do sistema (1–4) | Nível 4 (confirmado em 2026-10-14; ver documento da 2.41.0) |
| Nível de segurança proposto para esta mudança | **Nível 4, o mesmo do sistema — proposta SUJEITA À VALIDAÇÃO DO ESI.** Motivo: muda uma regra de autorização (quem vê uma entidade e a sua subárvore) acessível a uma credencial de integração |
| Versão | **2.106.0**, pendente — a mudança ainda não foi registrada em commit |
| Tag no controle de versão | Pendente |
| Data prevista de publicação | Pendente |
| Requisição de mudança (nº) | Pendente — obrigatória em nível 4 a cada versão instalada |
| Especificação | [S82 D10](../../features/systemic-api-cmdb-sync.md#d10--moving-an-entity-t719); guias: [API sistêmica §3.10](../../product-guides/systemic-api.md#310-moving-an-entity-to-another-parent), [tokens de API](../../product-guides/api-tokens.md#10-a-token-for-a-register-synchronisation) |
| Documentos anteriores da mesma superfície | [S77](S77-api-sistemica-e-tokens-documento-de-mudanca.md) e [S82](S82-sincronizacao-cmdb-api-sistemica-documento-de-mudanca.md) — tudo o que estabelecem continua valendo |

## Resumo da mudança

Um coletor externo que sincroniza um cadastro de ativos criou entidades sob um pai errado e não conseguia
corrigi-las: o `PATCH` não aceitava `parentId`, o `PUT …/by-external` recusava outro pai (400) e recriar no
lugar certo dava 409 `already_exists`. Agora:

1. **Escopo novo `entities:move`.** Exige as permissões `asset` e `entities_manage` e **só é emitido junto
   com `entities:write`** (400 `scope_needs_scope`); a rotação o mantém. Sozinho não alcança rota de escrita
   nenhuma: nenhuma ação o declara, exceto `GET /Systemic/v1/Whoami`.
2. **`PATCH /Systemic/v1/Entities/{id}` aceita `parentId`** (inteiro ≥ 1, ou `null` para a raiz), e o
   **`PUT …/by-external` com outro `parentId` move** em vez de responder 400. O mesmo pai continua sendo
   operação nula (sem escrita, mesma ETag, sem linha de trilha). `type` continua imutável.
3. **Regras da mudança de pai**, na ordem: `If-Match` (428/412); entidade no escopo (404); **pai novo no
   escopo, verificado antes da existência** (403, não confirma entidade oculta); mesmo pai = nada a fazer;
   `entities:move` (403 `insufficient_scope`); **pai antigo no escopo** (403); raiz só com escopo global e
   tipo `isRoot`; tipo criável por token (`type_not_movable`); pai existente (`parent_not_found`); tipo
   permitido em `allowedChildren` do pai (`type_not_allowed_here`); sem ciclo (`parent_cycle`).
4. **Propriedade que espelha o pai** (`derivedFromParent`: `mainOrganization`, `parentOrganizationUnit`)
   passa a nomear o novo pai na mesma gravação. Os descendentes não são regravados.
5. **Detecção pelo cliente.** `GET /Systemic/v1/Entities/Types` responde `movable` por tipo (ausente antes da
   2.106.0) e o Whoami lista `entities:move` em `scopes`.
6. **Regras de posição.** `EntityPlacementRules` (novo) reúne a checagem de `allowedChildren` (`AllowedUnder`,
   usada só pelo *create* e pelo movimento do token) e a de ciclo (`ClosesCycle`). Só `ClosesCycle` é
   compartilhada com o fluxo do usuário (`EntitiesService.AuthorizeEntityWrite`), que passou a chamá-la sem
   mudar o seu comportamento nem a ordem das suas verificações. `AuthorizeEntityWrite` **não** checa
   `allowedChildren`: só a tela e as ferramentas do agente o fazem — lacuna do servidor anterior a esta mudança,
   já registrada como T518 e não alterada aqui.

Sem alteração de esquema.

## O que foi alterado e onde

| Arquivo / módulo | Natureza da alteração |
|---|---|
| `src/Model/Findings/ApiTokenScopes.cs`, `ApiTokenScopeCatalog.cs` | Escopo `entities:move`; `Needs`/`NeededScopes` e `MissingCompanions` (escopo que exige outro) |
| `src/Model/Exceptions/ApiTokenIssuanceRefusedException.cs` | Código `scope_needs_scope` |
| `src/Model/Systemic/SystemicDtos.cs` | `SystemicEntityType.Movable` |
| `src/ServerServices/Findings/ApiTokensService.cs` | Emissão recusa `entities:move` sem `entities:write` |
| `src/ServerServices/Services/EntityPlacementRules.cs` (novo), `EntitiesService.cs` | Regras de posição compartilhadas (sem mudança no fluxo do usuário) |
| `src/ServerServices/Systemic/SystemicEntitiesService.cs`, `ISystemicEntitiesService.cs`, `ISystemicBatchService.cs`, `SystemicBatchService.cs` | Planejamento e aplicação da mudança de pai; `mayMove` levado do controlador ao serviço e a cada item do lote |
| `src/API/Controllers/Systemic/SystemicEntitiesController.cs`, `SystemicBatchController.cs`, `SystemicWhoamiController.cs` | `MayMove(User)` decidido pelo mesmo `RequireApiScopeAttribute.Admits`; Whoami declara o escopo |
| `src/GUIClient/Tools/ApiTokens/ApiTokenIssueForm.cs`, `ApiTokenText.cs`, `Resources/Localization*.resx` | A tela de emissão oferece o escopo e avisa quando falta `entities:write` |

## Componentes básicos de segurança

| Campo | Valor |
|---|---|
| Algum componente de segurança foi alterado? | **Sim — autorização: escopo novo `entities:move` e uma escrita que muda a visibilidade de uma entidade e da sua subárvore.** Autenticação, trilha de auditoria e armazenamento de segredos não foram alterados |
| Quem solicitou | Responsável pelo produto, para o coletor de sincronização |
| **Verificação/homologação da equipe de segurança** | **Pendente** (NRM §5.4.2) |

## Ameaças e controles

Cada controle cita o teste que o estabelece (`API.Tests`, `ServerServices.Tests`, `GUIClient.Tests` e, a
classe `…MariaDb…`, `DAL.IntegrationTests`).

| Ameaça | Controle | Evidência |
|---|---|---|
| **Um token com `entities:move` esvazia o escopo de outro token** (retira uma entidade da subárvore a que o outro está vinculado) | O pai antigo também precisa estar no escopo do token; sair da raiz exige escopo global | `SystemicEntityTokenMoveTest.TestAnOldParentOutsideTheScopeIsRefused`, `TestTheRootIsReachedAndLeftOnlyWithGlobalScope` |
| **Um token com `entities:move` expõe uma entidade a outro escopo** (a coloca sob a subárvore de outro token) | O pai novo precisa estar no escopo do token, verificado antes da existência (403 igual para oculto e inexistente); a raiz só com escopo global | `SystemicEntityTokenMoveTest.TestANewParentOutsideTheScopeIsRefusedBeforeItsExistence`, `TestTheRootIsReachedAndLeftOnlyWithGlobalScope`, `TestAMissingParentIsRefusedForAGlobalCaller` |
| Mover o que o token não vê | Entidade fora do escopo é 404, como na leitura | `SystemicEntityTokenMoveTest.TestAnEntityOutsideTheScopeIsNotFound` |
| Um token de escrita comum passa a mover | Mover exige `entities:move` além de `entities:write`; na rota simples e em cada item do lote | `SystemicEntityTokenMoveTest.TestATokenWithoutTheMoveScopeIsRefused`; `SystemicBatchTest.TestAMovingItemNeedsTheMoveScopeAsItsSingleRouteDoes` |
| `entities:move` sozinho alcança escrita | Nenhuma ação o declara exceto o Whoami; emitido só com `entities:write` (servidor e tela) | `ApiTokenScopeConfinementTest.TestTheMoveScopeAloneReachesNoWriteRoute`; `ApiTokenScopeInventoryTest.TestWhoamiIsOneReadReachableByEverySystemicScopeOnly`; `ApiTokensServiceDelegationTest.TestTheMoveScopeIsNotIssuedWithoutTheWriteScope`, `TestTheMoveScopeIsIssuedWithTheWriteScopeAndKeptByRotation`; `ApiTokenScopeCatalogTest.TestTheMoveScopeIsOfferedAndNeedsTheWriteScope`, `TestEachScopeRequiresItsPermissions`; `ApiTokenIssueFormTest.TestTheMoveScopeNeedsTheWriteScope` |
| Corromper a árvore (ciclo, tipo fora do lugar, tipo que o token não gere), em gravações **sequenciais** | `allowedChildren`/`isRoot` como no *create* (`AllowedUnder`); ciclo pela mesma `ClosesCycle` do fluxo do usuário; tipo criável por token. Movimentos **simultâneos** não são serializados (risco residual 6) | `SystemicEntityTokenMoveTest.TestAParentThatIsTheEntityOrADescendantIsACycle`, `TestATypeTheNewParentDoesNotAllowIsRefused`, `TestATypeATokenDoesNotCreateIsNotMoved`; ciclo do fluxo do usuário inalterado: `EntityHierarchyEndToEndTest.TestARe_parentThatWouldCloseACycleIsRefused` |
| Gravação sobre uma versão vencida, em gravações **sequenciais** | `If-Match` obrigatório (428 sem ele, 412 vencido); `parentId` entra na ETag. Duas gravações **simultâneas** com a mesma ETag não são serializadas (risco residual 6) | `SystemicEntityTokenMoveTest.TestAMoveNeedsTheCurrentEtag`; `SystemicEntityMoveMariaDbTests.TestAMoveMovesUpdatedAtAnswersTheStoredEtagAndAuditsTheParent` |
| Distinguir um pai oculto da raiz | `"parentId": null` é o pai que o chamador vê, tanto para a raiz quanto para um pai fora do escopo: operação nula nos dois casos | `SystemicEntityTokenMoveTest.TestNullForAnEntityWhoseParentIsHiddenIsTheParentTheCallerSees`, `TestTheRootIsReachedAndLeftOnlyWithGlobalScope` |
| Mudança de visibilidade sem rastro | Trilha `<login> via api token <keyId>` com o pai antes e depois; `updatedAt` movido | `SystemicEntityTokenMoveTest.TestAPatchMovesAnItServiceStillOwnerPendingAndAuditsTheParentBeforeAndAfter`; `SystemicEntityMoveMariaDbTests.TestAMoveMovesUpdatedAtAnswersTheStoredEtagAndAuditsTheParent` |
| A carga diária passa a gravar (ou a mover) sem querer | O mesmo pai é operação nula, com ou sem `entities:move`: mesma ETag, nenhuma linha | `SystemicEntityTokenMoveTest.TestTheStoredParentIsANoOpThatWritesNothing`; `SystemicExternalIdentityTest.TestAPutUpdateAcceptsTheCreateFieldsOnlyWhenTheyMatch` |
| Mudar o tipo por esta via | `type` continua imutável (`PATCH`: 400 `unknown_field`; `PUT`: 400 `invalid_field`) | `SystemicEntityTokenMoveTest.TestTheTypeStaysImmutableAndTheParentIdIsValidated` |
| Detalhe interno exposto num erro | As recusas do movimento são `SystemicRequestException` com código e mensagem fixos, mapeadas para `{ error, message }` por `SystemicControllerBase`; num lote, uma falha inesperada de um item é 500 `internal_error` sem a causa. Uma falha inesperada numa rota simples segue o tratamento global da API, que esta mudança não alterou nem testou | Códigos fixos: `SystemicEntityTokenMoveTest.TestATokenWithoutTheMoveScopeIsRefused`, `TestANewParentOutsideTheScopeIsRefusedBeforeItsExistence`, `TestAMissingParentIsRefusedForAGlobalCaller`, `TestATypeTheNewParentDoesNotAllowIsRefused`, `TestAParentThatIsTheEntityOrADescendantIsACycle`, `TestATypeATokenDoesNotCreateIsNotMoved`; lote: `SystemicBatchServiceTest.TestAnUnexpectedFailureIsThatItemsBare500AndTheNextItemsRun` (`ServerServices.Tests`) |

**Pendente de aprovação humana (não pode ser fechado aqui, nem presumido aprovado):**

- **ESI** — o escopo novo `entities:move`; a regra de escopo nos dois pais; a proposta de nível de segurança
  acima; a verificação de segurança antes da produção.
- **DPO** — mover uma pessoa (`person` é criável por token desde o T702, logo também móvel) muda quem vê o
  nome dela; confirmar que isso não altera a base legal do tratamento.
- **DCI** — confirmação de que a mudança não altera tratamentos sob controladoria da organização.
- **CSI** — ciência da nova capacidade de uma credencial de integração.

## Riscos residuais e não conformidades abertas

1. **Fluxo do usuário não atualiza a propriedade que espelha o pai.** Ao mover pela tela de edição ou pela
   ferramenta `MoveEntity` do agente, `mainOrganization`/`parentOrganizationUnit` mantém o valor antigo
   (inconsistência anterior a esta mudança, fora do escopo; o fluxo do usuário não foi alterado). O token
   atualiza a propriedade, como o *create* a preenche; os dois fluxos divergem até uma correção do lado do
   usuário.
2. **Regra de raiz mais estrita que a do usuário.** O token precisa de escopo global para **sair** da raiz;
   o usuário só para chegar a ela. Intencional (uma entidade na raiz não pertence a subárvore nenhuma).
3. **`"parentId": null` explícito numa atualização** antes era ignorado. Agora é comparado com o pai que o
   chamador vê: para uma entidade na raiz **ou** cujo pai está fora do escopo (a leitura responde `parentId: null`
   nos dois casos), continua sendo operação nula, de modo que os dois casos não se distinguem e o `PUT` diário da
   unidade vinculada ao token não grava nada (`SystemicEntityTokenMoveTest.TestNullForAnEntityWhoseParentIsHiddenIsTheParentTheCallerSees`,
   `TestTheRootIsReachedAndLeftOnlyWithGlobalScope`). Para uma entidade cujo pai o chamador vê, `null` pede mover
   para a raiz: um token sem escopo global ou sem `entities:move` passa de 200 (ignorado) a 403, sem escrita; um
   token global com `entities:move` leva à raiz um tipo `isRoot`.
4. **Várias instâncias da API** (T699): a árvore de entidades fica em cache por até 30 s por processo; em
   outra instância, o escopo pode refletir o pai antigo por esse tempo depois de um movimento.
5. **Trilha de auditoria fora de instância separada e somente-INSERT** — lacuna do produto inteiro (S77).
6. **Gravações simultâneas não são serializadas.** A ETag e o ciclo são verificados e depois gravados sem
   token de concorrência nem bloqueio de linha: dois `PATCH` com a mesma ETag podem passar ambos (o último
   vence), e dois movimentos cruzados no mesmo instante (A sob B e B sob A) podem passar ambos pela checagem de
   ciclo e gravar um ciclo. Já existia em todo `PATCH` sistêmico e no fluxo do usuário (S77, "No serialisation
   of two writers on one record"); o movimento herda a lacuna. Não corrigido aqui porque a correção não é local:
   uma coluna de concorrência em `entities` muda todo escritor, inclusive o fluxo do usuário; uma transação que
   reverifica ETag e ciclo não serializa sob REPEATABLE READ sem `SELECT … FOR UPDATE` na linha e na cadeia de
   ancestrais, o que exige um teste de concorrência em MariaDB; e um bloqueio só para movimentos do token deixaria
   o fluxo do usuário e os `PATCH` comuns de fora. Os testes deste trabalho provam apenas o caso sequencial.
   Mitigação operacional: o integrador envia os movimentos de entidades relacionadas um após o outro.
7. **`allowedChildren` não é checado pelo servidor no fluxo do usuário** (`PUT /Entities/{id}` que muda o pai),
   só pela tela e pelas ferramentas do agente — lacuna anterior, registrada como T518; não alterada.

**Regra de bloqueio (NRM §5.3.7).** Nenhuma falha grave ou crítica conhecida deste trabalho permanece aberta.
O risco 6 (corrida que pode gravar um ciclo) fica para a classificação da ESI.

## Verificações de segurança

| Verificação | Resultado |
|---|---|
| Testes automatizados | Em 2026-12-29: testes novos vistos falhando no código anterior (a classe MariaDB só por não compilar contra a assinatura antiga) e passando depois. `dotnet build src/netrisk.sln` sem erro; `API.Tests` 3325 sem falha (namespace `API.Tests.Security`: 753); `GUIClient.Tests` 9532 sem falha (3 ignorados); `ServerServices.Tests` 7874 com 3 falhas sem relação com esta mudança (`EntityScopeHierarchyTest.TestEveryFilteredTypeIsCovered`, tipos de topologia de outra frente ainda sem catálogo; `CertificatePinTest` e `Net10PluginLoadingTest`, que passam isolados); classes `*Systemic*`, `*ApiToken*` e `*EntitiesService*` 367 sem falha após a última alteração; `DAL.IntegrationTests` `SystemicEntityMoveMariaDbTests` 2 de 2 (MariaDB); `./build.sh LintUi` 0 violação. Testes de UI headless **não executados** (S54 §3) |
| Observação contra API em execução | **Não realizada** |
| SAST (CodeQL), `scan-dependencies.sh` | Pendente (nenhuma dependência alterada) |
| Verificação de segurança da equipe de segurança | **Pendente** |

## Autorizações

| Autorização | Responsável | Data | Situação |
|---|---|---|---|
| ESI — escopo `entities:move` e regra de escopo nos dois pais | | | Pendente |
| ESI — validação do nível de segurança proposto (nível 4) | | | Pendente |
| DPO — mover pessoas por token | | | Pendente |
| DCI | | | Pendente |
| CSI | | | Pendente |
| Homologador de sistemas (TIC) | | | Pendente |
| Coordenador — autorização para produção | | | Pendente |

## Plano de rollback

Reinstalar a tag da versão anterior; não há esquema a desfazer. Uma API anterior à 2.106.0 não conhece
`entities:move`: o escopo é descartado na leitura do token (o token só perde a capacidade de mover) e o
`PUT …/by-external` com outro pai volta a responder 400. Entidades já movidas ficam onde estão; para
desfazer um movimento, um usuário move a entidade de volta. Para suspender só a capacidade, sem rollback:
emita um token substituto sem `entities:move` e revogue o atual.
