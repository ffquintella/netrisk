# Documento de Mudança — API sistêmica de entidades e hosts e permissões delegadas de tokens (S77, M90)

> Atende: NRM §5.3.1 (Mudanças), §5.4.2 (regras de manutenção). Deve ser concluído **antes** de colocar
> em produção. Este documento **não** registra aprovação: os portões da equipe de segurança e do DPO
> estão pendentes. Cada afirmação de segurança abaixo cita o teste ou o código que a estabelece.

## Identificação

| Campo | Valor |
|---|---|
| Sistema | NetRisk — gestão de riscos, vulnerabilidades e incidentes |
| Nível de classificação (1–4) | Nível 4 (confirmado em 2026-10-14; ver documento da 2.41.0) |
| Versão | Pendente — a primeira publicada após a 2.92.0 |
| Tag no controle de versão | Pendente — a mudança ainda não foi registrada em commit |
| Data prevista de publicação | Pendente |
| Requisição de mudança (nº) | Pendente — obrigatória em nível 4 a cada versão instalada |
| Especificação | [S77](../../features/systemic-api-entities-hosts.md); guias: [API sistêmica](../../product-guides/systemic-api.md), [tokens de API](../../product-guides/api-tokens.md) |

## Resumo da mudança

1. **Lacunas de token corrigidas (T580–T583, T586).** Um token não leva mais nenhuma *role* (NR-2026-040);
   a emissão em nome de outro usuário recusa um dono desconhecido, desabilitado ou mais privilegiado
   (NR-2026-041); o vínculo a uma entidade só estreita o escopo do dono e um vínculo cuja entidade foi
   excluída inutiliza o token (NR-2026-042, NR-2026-043); cada token tem seu próprio limite de taxa
   (NR-2026-044); o último uso não gera mais uma linha de auditoria por requisição e o hash do segredo
   não chega à trilha (NR-2026-045).
2. **Delegação (T584, T587).** Um token novo leva apenas as permissões que recebeu, intersectadas a cada
   requisição com as que o dono tem naquele momento; escopo global só quando delegado.
3. **Confinamento (T585).** Um token delegado só alcança as ações que declaram um de seus escopos. Os
   tokens antigos ("legados") seguem a configuração `api_tokens_scope_confinement` (`observe` por padrão).
4. **API sistêmica (T588, T589).** `/Systemic/v1/Entities`, `/Systemic/v1/Hosts` e `/Systemic/v1/Whoami`:
   contrato versionado, escopo de entidade aplicado, fora do escopo = 404, esquema de entrada estrito,
   `If-Match` obrigatório nas escritas.
5. **Autoatendimento e rotação (T590, T592).** `/ApiTokens/mine` sob a permissão `api_tokens_own`,
   rotação com sobreposição, telas do cliente desktop.
6. **Atribuição (T591).** Escritas de um token registradas como `<login> via api token <keyId>`; o dono
   é avisado quando outra pessoa emite, rotaciona ou revoga um token em seu nome.
7. **Correções da observação em execução (T594).** Ver *Defeitos encontrados na observação*.

Alteração de esquema: **versão 139** — aditiva (colunas novas em `api_tokens`, tabela
`api_token_permissions`, permissão `api_tokens_own`, seis linhas de `settings`); `Structure/139.sql`
reaplicável, `Data/139.sql` em transação.

## O que foi alterado e onde

| Arquivo / módulo | Natureza da alteração |
|---|---|
| `src/API/Security/ApiTokenAuthenticationHandler.cs` | Sem *role*; interseção ao vivo; vínculo verificado a cada requisição; tipo, confinamento e limite como *claims* |
| `src/API/Security/ApiTokenScopeConfinement.cs` (novo), `PermissionPolicyProvider.cs`, `DefaultPolicyProvider.cs` | Requisito de confinamento em toda política |
| `src/API/Security/ApiTokenRateLimiting.cs` (novo), `src/API/Program.cs` | Limite por token após a autenticação |
| `src/API/Security/JwtAuthenticationHandler.cs` | Ignora portadores `nrk_`/`scim_` (T594) |
| `src/API/Controllers/Systemic/*` (novo), `MyApiTokensController.cs` (novo), `ApiTokensController.cs` | Rotas novas; filtros de dono e estado |
| `src/ServerServices/Systemic/*` (novo), `src/ServerServices/Findings/ApiTokens*.cs` | Projeção, ETag, regras de emissão, delegação, rotação, avisos ao dono |
| `src/SharedServices/DataPolicy/EntityPropertyPolicy.cs` | Política de propriedades de entidade compartilhada entre a API e o desktop |
| `src/DAL/Context/AuditableContext.cs`, `NRDbContext.Aspm.cs`, `src/DAL/Entities/ApiToken*.cs`, migration `ApiTokenDelegation`, `src/ConsoleClient/DB/{Structure,Data}/139.sql` | Versão 139; hash e último uso fora da trilha; um sucessor por token (índice único) e `revoked_at` como token de concorrência |
| `src/GUIClient/...`, `src/ClientServices/...` | Telas de tokens e cliente REST |

## Componentes básicos de segurança

| Campo | Valor |
|---|---|
| Algum componente de segurança foi alterado? | **Sim — autenticação (dois *handlers*), autorização (confinamento, delegação), limitação de taxa e trilha de auditoria** |
| Quem solicitou | Responsável pelo produto |
| **Verificação/homologação da equipe de segurança** | **Pendente** (NRM §5.4.2) |

## Conformidade com a norma corporativa de segurança

**Conforme**, com a evidência de cada item:

| Item | Evidência |
|---|---|
| Ponto único de autenticação (os esquemas existentes) | `ApiTokenAuthenticationHandler`; `JwtHandlerLeavesOtherBearersTest` |
| Autorização no servidor, por objeto; fora do escopo = 404 | `SystemicEntitiesControllerTest.TestAnEntityOutsideTheScopeIsNotFoundLikeAMissingOne`, `SystemicHostsControllerTest.TestAHostOutsideTheScopeIsNotFoundLikeAMissingOne`; escopo verificado antes da existência: `TestCreateChecksTheParentsScopeBeforeItsExistence`, `TestCreateChecksTheEntitysScopeBeforeItsExistence` |
| Menor privilégio por credencial | `ApiTokensServiceDelegationTest.TestDelegatedMustBeASubsetOfIssuerAndOwner`, `ApiTokenAuthenticationHandlerTest.TestADelegatedTokenCarriesOnlyTheIntersection`, `TestAPermissionTheOwnerLostIsNotCarried`, `ApiTokenScopeConfinementTest.TestADelegatedTokenIsRefusedOnEveryActionThatDeclaresNoneOfItsScopes` |
| Nenhum token alcança rota de administrador | `ApiTokenAdminOnlyRefusalTest.TestATokenOfAnAdministratorRoleMemberIsRefusedOnPutUserPermissions`, `ApiTokenAuthenticationHandlerTest.TestATokenOfAUserInTheAdministratorRoleCarriesNoRoleClaim` |
| Um token não emite tokens | `ApiTokenScopeInventoryTest.TestTheTokenAdministrationIsClosedToTokens`, `TestTheSelfServiceTokenManagementIsClosedToTokens` |
| Segredo em hash de mão única, nunca registrado | `ApiTokensAndGateTest`; `AuditableContextTest.TestTheTokenHashNeverReachesTheTrail` |
| Validade de no máximo 6 meses por padrão | `ApiTokensServiceManagementTest.TestANewTokenAlwaysExpiresWithinTheCeiling`, `TestRotationNeverExtendsTheOldTokensExpiry` |
| Tamanho máximo em toda entrada; esquema estrito | `SystemicEntitiesControllerTest.TestAFilterOverTheTextLimitOrAnUnknownSortIsRefused`, `TestAnUnknownOrRiskContextFieldIsRefusedAndNothingIsWritten`; `SystemicHostsControllerTest.TestLongTextIsRefusedNotCut`, `TestACreateBodyIsReadStrictly` |
| Dado pessoal não exposto | `SystemicEntitiesControllerTest.TestEveryPropertyOfAPersonIsWithheld`, `SystemicHostsControllerTest.TestPropertiesAreNeverOnTheWire`, `EntityPropertyPolicyParityTest` |
| Consultas parametrizadas | a única SQL escrita à mão nos serviços novos é o `ExecuteSqlInterpolatedAsync` de `SystemicEntitiesService.UpdateAsync`, que parametriza o id; o resto é LINQ do EF |
| Emissão, rotação, revogação e delegação registradas; escrita atribuída ao token | `AgentAttributionTest.TestATokenRequestIsRecordedViaItsKeyId`, `ApiTokenAuthenticationHandlerTest.TestATokensWritesAreRecordedAsItsOwnerViaItsKeyId`, `ApiTokensServiceManagementTest.TestAnOwnerIsToldWhenSomebodyElseActsOnTheirToken` |
| Erros registrados em log, não exibidos | respostas `{ error, message }` sem detalhe interno; 500 sem corpo nos controladores de token |

**Interpretação a confirmar pela equipe de segurança.** A regra do G-002 *autorizar por perfil, nunca
diretamente por usuário*: a delegação de um token é um **estreitamento**, por credencial, do que o perfil
do dono já concede, nunca uma concessão; a emissão em autoatendimento é concedida por perfil
(`api_tokens_own`).

**Pendente de aprovação humana (não pode ser fechado aqui):**

- equipe de segurança — aprovação da API sistêmica como mecanismo de integração (toda integração);
- equipe de segurança — verificação de segurança antes da produção;
- equipe de segurança — alteração de componente básico de segurança (autenticação e permissões);
- DPO — revisão dos campos de host e entidade devolvidos (IP, MAC, nomes de host: identificadores de
  dispositivo; S77 Q10, Q13) e da retenção de `last_used_ip`, dado pessoal quando o dono é uma pessoa;
- responsável pelo produto — quando passar os tokens legados a `enforce` (S77 Q1).

## Não conformidades abertas

Cada uma é registrada aqui para decisão, não corrigida em silêncio:

1. **Prova recente na criação de credencial (NRM §5.3.1, S77 Q5) — não construída.** Emitir ou
   rotacionar um token não pede senha nem segundo fator. O produto não tem *step-up* para uma única
   ação. `/ApiTokens/mine` recusa campos desconhecidos (`MyApiTokensControllerTest.TestAFieldSelfServiceDoesNotTakeIsRefused`),
   então nem a senha pode ser enviada. **Precisa de decisão da equipe de segurança:** aceitar o risco
   ou exigir o mecanismo antes da produção.
2. **Trilha de auditoria fora de instância separada e somente-INSERT (NRM §5.3.1).** As linhas de
   emissão, rotação, revogação e as escritas dos tokens ficam em `audit_logs` no banco de produção, e a
   conta da aplicação tem `DELETE` nela. Lacuna do produto inteiro, não introduzida aqui (item 5 do
   documento da 2.58.0–2.64.0).
3. **Duas escritas concorrentes de entidade ou host não são serializadas.** O `If-Match` protege
   escritas em sequência (`SystemicEntitiesControllerTest.TestAPatchNeedsTheCurrentEtag`); duas que
   passam pela verificação no mesmo instante gravam ambas (não há *row version*). As rotações deixaram
   de estar nesta lacuna (ver *Defeitos encontrados na revisão*): `uq_api_tokens_replaces_token_id` é
   único e `revoked_at` é token de concorrência (`ApiTokenRotationRaceTests`, MariaDB).
4. **Tokens legados continuam sem confinamento até `api_tokens_scope_confinement=enforce`.** Em
   `observe`, um token legado alcança toda rota que só exige usuário válido, com todas as permissões
   do dono (NR-2026-038, aberta; `ApiTokenScopeConfinementTest.TestALegacyTokenUnderObservationKeepsItsReach`).
   O procedimento de passagem está no [guia de tokens](../../product-guides/api-tokens.md#5-confinement-and-moving-legacy-tokens-to-enforce).
5. **Horários de entidade fora da regra UTC (Track 6).** `createdAt` é gravado pelo código na hora local
   do host da API; `updatedAt` é gerado pelo banco (`ON UPDATE CURRENT_TIMESTAMP`) na hora do servidor
   do banco. Os dois podem estar em fusos diferentes — observado em T594, com o banco e a API em fusos
   distintos.
   Converter exige migrar os dados existentes e todos os outros gravadores de entidade.
6. **Lista de rede permitida por token (T596, entregue no M110, versão de banco 142).** É a quinta das
   sete condições da exceção de rotação anual da norma. A lista é opcional por token: a exceção só se
   aplica a um token emitido com ela; sem ela, vale a rotação de 6 meses. Atrás de um proxy reverso a
   API vê o endereço do proxy, e a configuração explícita de proxies confiáveis é a tarefa T696; até
   lá, a lista não distingue os clientes atrás do proxy.
7. **Limites em memória, por processo.** Janela de taxa, *throttle* do último uso e deduplicação dos
   avisos de observação: com N instâncias da API, um token tem até N vezes o seu limite.

**Regra de bloqueio (NRM §5.3.7).** As lacunas G2 e G3 (provisoriamente altas) estão corrigidas
(NR-2026-040, NR-2026-041). Nenhuma falha grave ou crítica deste trabalho permanece aberta.

## Verificações de segurança

| Verificação | Resultado |
|---|---|
| Testes automatizados | `API.Tests`, `ServerServices.Tests` completos e as suítes MariaDB das tokens (`ApiTokenEntityDeletionTests`, `ApiTokenDelegationModelTest`, `SchemaUpgradeRetryTests`, `StringColumnTypeGuardTest`, `SystemicWriteRoundTripMariaDbTests`) executados em 2026-12-22: `API.Tests` 2582 sem falha, `ServerServices.Tests` 7213 sem falha (1 ignorado), as suítes MariaDB 13 de 13. Após as correções da revisão, no mesmo dia: `API.Tests` 2585 sem falha, `ServerServices.Tests` 7221 sem falha (1 ignorado), `ApiTokenRotationRaceTests` e `SystemicEntityListMariaDbTests` sem falha, e `DAL.IntegrationTests` completo 294 de 299 — as 5 falhas estão em `AssessmentAnswerEvidenceSchemaTests` e `CommitteeSecretarySchemaTests`, que não usam a versão 139 nem arquivo alterado por este trabalho |
| Observação contra API em execução | **Realizada em 2026-12-22 (T594)**, contra uma API local e um MariaDB descartável, com dados inventados: token confinado recusado; token delegado estreitado quando o dono perdeu uma permissão; legado em `observe` permitido com aviso e recusado em `enforce`; 429 com `Retry-After`; rotação com as duas credenciais válidas na sobreposição (o fim da sobreposição foi **simulado** adiantando `expires_at`); entidade vinculada excluída → token 401, estado *Entity deleted*; vínculo fora do escopo do dono → 403 |
| Telas do cliente desktop | **Não observadas** em execução (T671); testes de UI headless **não executados** (S54 §3) |
| SAST (CodeQL), `scan-dependencies.sh` | Pendente |
| Verificação de segurança da equipe de segurança | **Pendente** |

## Defeitos encontrados na observação (T594)

| Defeito | Situação | Teste de regressão (visto falhando antes) |
|---|---|---|
| `POST /Systemic/v1/Hosts` respondia uma ETag que a leitura seguinte não reproduzia; o primeiro `PATCH` recebia 412 | Corrigido | `SystemicWriteRoundTripMariaDbTests.TestACreatedHostAnswersTheEtagItsNextReadComputes` |
| `PATCH` de entidade pelo mesmo autor não movia `updatedAt`; `updatedSince` perdia a mudança e a ETag respondida divergia | Corrigido | `SystemicWriteRoundTripMariaDbTests.TestAnEntityPatchedAgainByTheSameActorMovesUpdatedAtAndAnswersTheStoredEtag` |
| Toda requisição com token `nrk_`/`scim_` gerava um erro de JWT malformado no log e um 401 do *handler* JWT | Corrigido | `JwtHandlerLeavesOtherBearersTest.TestATokenOfAnotherSchemeIsLeftToItsOwnHandler` (controle: `TestAMalformedJwtIsStillRefused`) |
| `Whoami` listava `global_scope` como dormente num token com escopo global em vigor | Corrigido | `SystemicWhoamiControllerTest.TestGlobalScopeInEffectIsListedEffectiveNotDormant` |
| Um 401 de token não traz `WWW-Authenticate` (antes trazia um *realm* Basic incorreto) | Aberto, baixo | — |
| Uma recusa por confinamento registra o aviso uma vez por política avaliada (observado 4 vezes numa requisição) | Aberto, baixo | — |
| `database init` num banco vazio para na versão 31 (`Structure/32.sql` vazio); `database update` conclui | Aberto, anterior a esta mudança | — |

## Defeitos encontrados na revisão

Uma revisão independente da mudança, antes do commit, encontrou três defeitos; os três foram corrigidos, cada um
com teste de regressão visto falhando antes.

| Defeito | Situação | Teste de regressão (visto falhando antes) |
|---|---|---|
| Duas rotações simultâneas do mesmo token geravam dois sucessores válidos; uma revogação gravada durante a rotação ganhava um sucessor válido ou, sem sobreposição, tinha o motivo `Manual` sobrescrito por `Rotated` | Corrigido: índice único do sucessor (409 `token_not_rotatable`) e fim do token antigo condicionado a `revoked_at` (token de concorrência) | `ApiTokenRotationRaceTests` (MariaDB), `ApiTokenRotationRaceTest` |
| `q` e `sort=name` em `/Systemic/v1/Entities` usavam um nome que a resposta retém por parecer segredo, permitindo recuperá-lo por sondagem; `parentId` com um pai fora do escopo listava seus filhos visíveis, confirmando o vínculo oculto | Corrigido: `q` e a ordenação usam só o nome exibido (um nome retido não casa e ordena como ausente); `parentId` fora do escopo responde a página vazia de um pai inexistente | `SystemicEntitiesControllerTest.TestQDoesNotMatchAWithheldName`, `TestSortByNameDoesNotOrderByAWithheldName`, `TestAParentOutsideTheScopeIsAnsweredLikeAMissingOne` |
| A emissão por uma pessoa (própria ou em nome de outro) aceitava os escopos não oferecidos `risks:read` e `plugins:sync`, e `global_scope` junto de um vínculo de entidade | Corrigido: 400 `scope_not_issuable` e 400 `global_scope_with_binding`; o caminho do provisionador de sincronização não mudou | `ApiTokensServiceDelegationTest.TestAPersonsRequestNamingAScopeThatIsNotOfferedIsRefused`, `TestGlobalScopeIsNotDelegatedToABoundToken` |

## Autorizações

| Autorização | Responsável | Data | Situação |
|---|---|---|---|
| Segurança — mecanismo de integração (API sistêmica) | | | Pendente |
| Segurança — componentes básicos alterados (autenticação, permissões, auditoria) | | | Pendente |
| Segurança — prova recente na emissão (Q5): aceitar ou exigir | | | Pendente |
| DPO — campos de host e entidade, `last_used_ip` (Q10, Q13) | | | Pendente |
| Homologador de sistemas (TIC) | | | Pendente |
| Coordenador — autorização para produção | | | Pendente |

## Plano de rollback

Reinstalar a tag da versão anterior. A versão 139 é aditiva e o código anterior ignora as colunas
novas, mas **o rebaixamento não é suportado**: uma API anterior lê os tokens delegados como legados
(todas as permissões do dono) e descarta os escopos novos (`ApiTokenScopes.Parse`), e não aplica o
confinamento nem o limite por token. Antes de reinstalar, revogue os tokens emitidos depois da
mudança (`UPDATE api_tokens SET revoked_at = UTC_TIMESTAMP() WHERE inherits_user_permissions = 0 AND
revoked_at IS NULL`, registrado como mudança). Para recuar só o confinamento dos legados, basta
voltar `api_tokens_scope_confinement` a `observe`, sem rollback de versão.
