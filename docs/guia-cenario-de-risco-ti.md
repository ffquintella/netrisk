# Guia: como gerar um bom cenário de risco de TI

> Pesquisa feita em 2026-12-09. Fontes no fim. Onde uma fonte foi lida só por resumo de busca, o texto diz.

## 1. O que é (e o que não é) um cenário de risco

Um **cenário de risco** é uma história curta e concreta de *um evento* que pode acontecer e causar impacto ao negócio. A ISACA define o cenário de risco de TI como a descrição de um evento relacionado a TI que pode levar a impacto no negócio, se e quando ocorrer. A ISO/IEC 27005:2022 o trata como uma sequência de eventos que vai de uma causa inicial a uma consequência indesejada.

O cenário é o que torna o risco **analisável**: sem ele não há como estimar frequência e magnitude, nem escolher controles.

| Não é cenário | Por quê | Vira cenário assim |
|---|---|---|
| "Risco da nuvem" | Contêiner, não evento (exemplo do FAIR Institute) | "Atacante externo malicioso compromete a confidencialidade dos dados de clientes em buckets S3 públicos por configuração incorreta" |
| "Falta de patch" | Vulnerabilidade/achado, não evento | "Operador de ransomware explora o servidor VPN sem patch e indisponibiliza o ERP" |
| "Ataque cibernético" | Genérico demais, não se mede | Ver estrutura abaixo |

## 2. Estrutura mínima (os 4 elementos)

O FAIR Institute e a ISACA convergem no modelo **ator → efeito → ativo → (método)**:

1. **Ator de ameaça**: quem ou o quê age, **com a intenção** (malicioso externo, malicioso interno, acidental/erro, força maior).
2. **Ativo**: o que tem valor e será afetado (dado, sistema, processo, reputação). Estreite: "dados sensíveis em dispositivos móveis *perdidos ou roubados*", não "todos os dispositivos".
3. **Efeito**: qual propriedade se perde: confidencialidade, integridade, disponibilidade (ou privacidade).
4. **Método** (opcional): só inclua se a análise for **deliberadamente limitada** a ele (ex.: injeção de SQL). Se o escopo for amplo, omiti-lo é melhor. O FAIR Institute observa que basta uma tentativa bem-sucedida para haver perda, então nem sempre é preciso nomear ator ou vetor.

**Modelos de frase (declaração de risco), em uma só sentença:**

- OpenFAIR: *[Ator] afeta a [propriedade] de [ativo] via [método].*
- ISACA (clássico): *[Evento] causado por [causa], resultando em [consequência].*
- FAIR Institute (escopo): *Analisar o risco associado a [ator] [ação/efeito] [ativo].*

Exemplo bom: *"Cibercriminosos infectam endpoints com ransomware, criptografando arquivos e bloqueando estações, resultando em interrupção das operações."* (exemplo da ISACA)

## 3. Passo a passo

1. **Defina a pergunta e a decisão.** Quem vai ler (diretoria, dono do processo, auditoria) e qual decisão o cenário apoia (investir, aceitar, transferir)? Sem isso o escopo deriva e os especialistas respondem "não sei".
2. **Escolha o ativo/processo crítico** a partir dos objetivos de negócio (BIA, inventário, classificação). Comece pelo que mais dói perder.
3. **Identifique ameaças prováveis, não só possíveis.** Use histórico interno, incidentes do setor, inteligência de ameaças e MITRE ATT&CK. O FAIR Institute recomenda focar no provável; ameaças remotas inflam o registro.
4. **Defina o evento de perda** (o momento em que o ativo é de fato afetado). Teste do FAIR: *consegue enunciá-lo em uma frase?* Se não, ainda não dá para medir. Atenção ao exemplo do DDoS: "site fora do ar" e "site degradado" são eventos diferentes.
5. **Escreva a narrativa** (a ISACA sugere 4 a 6 frases): ativo, ator e intenção, circunstâncias e método, efeito para a organização, quando/com que frequência pode ocorrer.
6. **Destile a declaração de risco** em uma sentença para o registro e para relatórios.
7. **Una as duas abordagens da ISO 27005:2022**, que são complementares: *baseada em eventos* (panorama de ameaças e objetivos do negócio, boa para o nível estratégico) e *baseada em ativos* (ameaças e vulnerabilidades por ativo, boa para o nível operacional).
8. **Decomponha para analisar.** Relacione ameaças, vulnerabilidades, condições predisponentes e controles existentes (NIST SP 800-30 Rev. 1) e estime **frequência/probabilidade** e **magnitude/impacto** (financeiro, operacional, legal, reputacional).
9. **Registre no registro de riscos** com dono, controles atuais, tratamento e data de revisão (NIST IR 8286 trata o registro de riscos como a ponte para o risco corporativo).
10. **Revise** o cenário com quem opera o ativo e com o dono do negócio; reescreva o que for ambíguo.

## 4. Checklist de qualidade

- [ ] Descreve **um evento**, não um tema, ativo ou controle faltando.
- [ ] Tem ator (com intenção), ativo, efeito e, se justificado, método.
- [ ] Ativo **estreito**, com fronteira clara.
- [ ] Leitura de **uma única** interpretação; poucos termos, um verbo por ação (o FAIR Institute mostra que dois verbos parecidos confundem leitores não técnicos).
- [ ] Mensurável: dá para pedir frequência e impacto a especialistas.
- [ ] Provável, justificado por histórico, inteligência ou contexto.
- [ ] Ligado a um objetivo de negócio e a uma decisão.
- [ ] Impacto escrito em linguagem de negócio, não só técnica.
- [ ] Tem dono, data e referência de evidência (achado, incidente, avaliação).
- [ ] Não mistura cenários: dois efeitos ou dois ativos distintos viram dois cenários.

## 5. Erros comuns

- Escrever em torno do **ativo** ou da **tecnologia** ("risco da nuvem", "risco do Windows").
- Confundir **vulnerabilidade/achado** (CVE sem patch) com **evento**.
- Cenário **amplo demais** ("falha de TI"), que não se quantifica.
- Listar todo cenário **possível** em vez do provável; o registro vira ruído.
- Sem decisão ou público definidos.
- Esquecer o **efeito** (C, I ou D) ou a **intenção** do ator.
- Impacto só técnico ("servidor caiu"), sem consequência para o negócio.
- Descrever o cenário já com o controle ou a solução embutida.

## 6. Modelo para preencher, nos campos do NetRisk

O NetRisk já tem um cenário estruturado de quatro campos no risco (`scenario_cause`, `scenario_vulnerability`, `scenario_central_event`, `scenario_consequences`, mais `evidence_confidence`). Ele é uma variante do modelo "causa → evento → consequência" da ISO 27005 / ISACA, com a vulnerabilidade separada. O mapeamento é:

| Elemento do guia | Campo no NetRisk | Rótulo na tela (pt-BR) | Como preencher |
|---|---|---|---|
| Ator + intenção (+ método, se limitado) | `ScenarioCause` | Causa / ameaça | A fonte de ameaça ou a causa. Ex.: "Operador de ransomware, financeiramente motivado" |
| Condições, vulnerabilidade, controle ausente | `ScenarioVulnerability` | Vulnerabilidade / condição | A condição explorada. Ex.: "Acesso remoto sem MFA" |
| Evento de perda + ativo + efeito (C, I ou D) | `ScenarioCentralEvent` | Evento central | **Um único** evento. Ex.: "Criptografia dos servidores do sistema de faturamento" |
| Impacto de negócio | `ScenarioConsequences` | Consequências | O que o evento causa. Ex.: "Até 5 dias sem faturar; possível vazamento de dados de clientes" |
| Evidência que sustenta o cenário | `EvidenceConfidence` | Confiança na evidência | `Confirmed` (incidente, teste, achado de auditoria), `Indicative` (quase-incidente, relato de ameaça, caso análogo) ou `Hypothesis` (plausível, sem evidência) |
| Declaração de risco (uma frase) | `Subject` | Assunto | Obrigatório e **único**. Use a frase "ator + evento + ativo", curta |
| Narrativa, contexto, decisão, base das estimativas | `Notes` | Notas | 4 a 6 frases (seção 3, passo 5), mais a decisão que o cenário apoia |
| Frequência e impacto | Classificação do risco (probabilidade e impacto) | | Estimativa e base. Um risco novo nasce com probabilidade 1 e impacto 1: **classifique depois** |
| Categoria e fonte | `Category`, `Source` | | Das listas do NetRisk, obrigatórias na criação |
| Dono / gestor | `Owner`, `Manager` | | Quem responde pelo risco e quem o gerencia |
| Ativo ou área afetada | `Entity` (entidade) | | Escopo organizacional do risco |
| Tratamento e controles | Mitigação (`Mitigation`), plano de resposta (`IncidentResponsePlan`) | | Mitigar, transferir, aceitar, evitar; plano de resposta quando houver |
| Método e técnicas | Técnicas ATT&CK do risco | | Só se o escopo for limitado a um método |
| Achados que sustentam | Vulnerabilidades (`Vulnerabilities`) e achados ligados | | Referências da evidência |
| Revisão | Revisão de gestão (`MgmtReview`) | | Periodicidade e próxima data |

> Nota: este mapeamento foi lido do código (`src/DAL/Entities/Risk.cs`, `NRDbContext.RiskScenario.cs` e os `.resx` do GUIClient). Os nomes na tela vêm de `Localization.pt-BR.resx`; os demais rótulos da coluna são descrição minha. Não abri a tela para conferir o fluxo.

### Ficha (cole no cadastro)

```
Assunto:               <ator + evento + ativo, uma frase, único>
Categoria / Fonte:     <das listas do NetRisk>
Causa / ameaça:        <ator, intenção, método só se o escopo for limitado a ele>
Vulnerabilidade:       <condição ou controle ausente que permite o evento>
Evento central:        <UM evento: ativo + efeito C/I/D, com fronteira clara>
Consequências:         <impacto de negócio: financeiro, operacional, legal, reputacional>
Confiança na evidência:<Confirmed | Indicative | Hypothesis>
Notas:                 <narrativa de 4 a 6 frases; decisão apoiada; base das estimativas;
                        controles atuais; frequência esperada>
Classificação:         <probabilidade e impacto, com a base>
Dono / Gestor:         <pessoas>
Entidade:              <escopo>
Mitigação / Plano:     <tratamento, plano de resposta>
Revisão:               <data da próxima revisão>
```

### Exemplo preenchido

- **Assunto:** Ransomware via acesso remoto sem MFA indisponibiliza o faturamento
- **Causa / ameaça:** Operador de ransomware externo, malicioso, financeiramente motivado
- **Vulnerabilidade:** Acesso remoto (VPN) exposto sem MFA; EDR em apenas 70% dos servidores
- **Evento central:** Criptografia dos servidores do sistema de faturamento
- **Consequências:** Até 5 dias sem faturar; atraso de recebíveis; multa contratual
- **Confiança na evidência:** `Indicative` (achados de varredura da VPN, incidentes recentes no setor)
- **Notas:** Controles atuais: backup offline semanal. Se houver exfiltração de dados de clientes, abra **um segundo cenário** (efeito: confidencialidade).

(Exemplo ilustrativo, sem dados reais.)

### Regras que o NetRisk impõe ao preencher

- O **Assunto** é único: dois cenários parecidos precisam de frases distintas (ator, ativo ou efeito diferentes), o que reforça a regra "um cenário, um evento".
- O **Evento central** é singular ("o único evento que pode ocorrer", segundo a dica da tela). Se você precisou de "e" ou de dois verbos, separe em dois riscos.
- Existem tipos `RiskScenarioDuplicate` e `RiskScenarioDuplicateQuery` em `src/Model/Risks/Scenario/`, sugerindo uma checagem de cenários duplicados. Só vi os nomes dos arquivos, não o comportamento: confirme na tela. Em todo caso, busque antes de criar.

## 7. Fontes

- ISACA, [How to Write Strong Risk Scenarios and Statements](https://www.isaca.org/resources/news-and-trends/newsletters/atisaca/2021/volume-31/how-to-write-strong-risk-scenarios-and-statements) (lido na íntegra)
- FAIR Institute, [Starting Off on the Right Foot: How to Clearly Define a Risk Scenario Statement](https://www.fairinstitute.org/blog/starting-off-on-the-right-foot-how-to-clearly-define-a-risk-scenario-statement-for-fair-analysis) (lido na íntegra)
- FAIR Institute, [3 Key Steps to Scoping a Risk Analysis](https://www.fairinstitute.org/blog/3-key-steps-to-scoping-a-risk-analysis) e [Identify the Right FAIR Risk Scenarios](https://www.fairinstitute.org/blog/identify-right-fair-risk-scenarios) (só resumo de busca)
- FAIR Institute, [Cyber Risk Scenario Taxonomy (fev/2025)](https://www.fairinstitute.org/hubfs/FAIR%20CRM%20Body%20of%20Knowledge/FAIR%20Institute%20--%20Cyber%20Risk%20Scenario%20Taxonomy%20(February%202025).pdf) (só resumo de busca)
- ISACA, [IT Scenario Analysis in Enterprise Risk Management](https://www.isaca.org/resources/isaca-journal/past-issues/2011/it-scenario-analysis-in-enterprise-risk-management) e [Risk Scenarios Starter Pack](https://www.isaca.org/resources/news-and-trends/newsletters/atisaca/2022/volume-31/new-member-benefit-risk-scenarios-starter-pack) (só resumo de busca)
- NIST, [SP 800-30 Rev. 1](https://nvlpubs.nist.gov/nistpubs/Legacy/SP/nistspecialpublication800-30r1.pdf) e [IR 8286Ar1](https://nvlpubs.nist.gov/nistpubs/ir/2025/NIST.IR.8286Ar1.pdf) (só resumo de busca; os campos do registro não foram verificados)
- ISO/IEC 27005:2022, via [ANSI Blog](https://blog.ansi.org/iso-iec-27005-2022-security-risk-management/) e [Drata](https://drata.com/learn/iso-27001/iso-27005-2018-vs-2022) (fontes secundárias; a norma é paga e não foi lida)

**Limites:** os modelos de frase e o passo a passo são uma síntese minha a partir dessas fontes, não um método publicado por uma delas. O exemplo da seção 6 é ilustrativo, sem dados reais.
