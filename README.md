# PEGASU Studio

Editor de skins para Assetto Corsa (Windows). / Assetto Corsa skin editor (Windows).

## Versão 0.6.3
- Ponteiro seleciona estampas e pintura; janela Ajustes única; Esc ou segundo clique desselecionam
- Texto com as fontes do Windows e da pasta `fonts`
- Espelhar (os dois lados) e Não atravessar
- Pastas: Minhas imagens (temporária), Formas e Estampas padrão

## Versão 0.6.2
- As estampas de teste saíram; `decals/Padrão` fica para as oficiais

## Versão 0.6.1
- Corrigido: erro em sequência ao voltar para a Home depois de salvar uma skin
- Estampas padrão em `decals/Padrão`; pastas e imagens importadas ficam guardadas; `temp/workspace` para as temporárias
- Alças no objeto selecionado (redimensionar, esticar, girar, espelhar), guias de alinhamento e movimento ao vivo
- A posição das janelas é lembrada
- Cópias de recuperação com o histórico em `temp/recovery`, no menu Arquivo

## Versão 0.6.0
- Janela Estampa com tamanho, esticar, opacidade, ângulo, virar, alinhamento e cor (original, tingida ou chapada)
- Roda de cores com anel de matiz e triângulo, e paleta
- Pasta `decals` ao lado do programa (subpastas viram opções na lista); a antiga `library` é renomeada para ela
- Imagens e pastas importadas valem só até fechar o programa

## Versão 0.5.6
- Ampliação de imagens sem filete escuro ou claro ao lado das bordas
- 0.5.5: compressão mantém cores opostas no mesmo bloco

## Versão 0.5.4
- Skins compactadas em BC7 (um quarto do tamanho; opção "Sem perdas" em Salvar skin) e só as texturas que têm pintura são gravadas
- "Reto no carro": a estampa fica alinhada com o horizonte, qualquer que seja o ângulo da câmera
- A vista 2D procura a textura da lataria e avisa se não encontrar
- Inventário agora é Estampa, com botões de ícone e filtro por pasta
- Ajuste fino: passos menores na rodinha do mouse

## Versão 0.5.3
- Imagens aplicadas com mais nitidez: texturas pintadas em 4096 por padrão, ampliação bicúbica e redução por média de área
- A resolução (2048/4096/8192) pode ser trocada a qualquer momento; formas e imagens são redesenhadas a partir do original (o histórico de desfazer é zerado)
- Cor aplicada não escurece mais pelo sombreado da textura nas áreas claras; a prévia usa o mesmo escurecimento do material
- Recorte por retângulo, além do recorte com pincel
- Novo layout padrão de janelas, restaurado a cada abertura; o programa abre maximizado
- Ícones novos para Selecionar peça e Ajustar objeto

## Versão 0.5.2
- Borracha de objetos (O) e recorte com pincel (C): apagam ou mantêm só partes de uma forma ou imagem, sem tocar na pintura
- Pincel e objetos na mesma camada
- 0.5.1: corrige o fechamento do programa com imagens grandes; GIF fora dos formatos

## Versão 0.5
- Inventário: importar imagens ou uma pasta inteira (PNG, JPG, BMP, TIFF, ICO, WEBP, TGA, PSD, DDS DXT), exportar e remover; aba de formas
- Formas e imagens viram objetos editáveis: mover, redimensionar, girar, espelhar, duplicar e apagar, com valores exatos (ferramenta Ajustar, tecla T)
- Vista 2D da textura em tempo real
- Janelas redimensionáveis por todos os lados; janela de cor se reorganiza conforme o tamanho
- O inventário fica na pasta `library`, ao lado do programa (leve-a junto ao atualizar)

## Versão 0.4
- Novo motor 3D em Direct3D 11 (desenha só quando algo muda; texturas compactadas direto na placa, inclusive BC7)
- Carro em tela cheia, painéis flutuantes (mover, redimensionar, fechar, reabrir em Janela)
- Barra de ferramentas, barra de opções, camadas no estilo editor de imagem
- Prévia do pincel e das formas sobre o carro; tamanho de 1 mm a 2 m; resolução de pintura 1024/2048/4096
- Pintar todas as peças ou só uma; borracha; registro de erros em `pegasu-crash.log`

Bibliotecas: Vortice.Windows (MIT).

### 0.4.1
- Botão esquerdo pinta, direito gira a câmera
- Traços rápidos contínuos; bordas sem halo claro sobre a pintura do carro
- Escolha de várias peças; painéis redimensionáveis pelas bordas; visual refeito; texturas até 8192

## Versão 0.6.4
- Recorte: retângulo com prévia, vários retângulos se somam, clicar noutra estampa passa o recorte para ela
- Menos engasgos ao pintar; texturas de peças escondidas não são mais carregadas
- Espelhar mantém a mesma inclinação do outro lado; cópias ficam vinculadas (ícone de corrente nas camadas)
- Texto atualiza em tempo real, com contorno e sombra configuráveis
- Curvar estampas, projetar "Pela câmera" e "Ver além do carro"
- Câmera começa em 3ª pessoa; "Chapada" agora se chama "Recolorir"; barra superior sem corte

## Versão 0.6.5
- Balde de tinta (tecla G): tingir ou recolorir a peça clicada
- Brilho, contraste, saturação e nitidez nas estampas
- "Traço editável": o traço do pincel vira um objeto
- Arquivo → Começar de uma pintura em branco
- Pinturas pequenas (pinças) não voltam à cor antiga de longe; alinhamento à câmera sem cortes
- Botões renomeados e reorganizados

## Versão 0.6.6

- Botão **Gerar template de skin** na tela inicial: abre o carro já com a carroceria branca.
- A opção "Começar de uma pintura em branco" do menu Arquivo passou a se chamar **Gerar template de skin**.

## Versão 0.7.0

- **Memória:** só a pintura da lataria usa a resolução cheia; texturas pequenas do interior usam menos. O histórico de desfazer é comprimido e tem limite. A margem das texturas ocupa muito menos memória e prepara mais rápido.
- O contador no canto mostra também a RAM usada.
- **Gerar template de skin:** procura a lataria pelo que se vê de fora do carro. Se errar, escolha as peças e gere de novo.
- Adesivo selecionado ou alinhado à câmera: a moldura é reta e não acompanha mais a superfície.
- A barra de cima encolhe um pouco em vez de cortar botões.
- Formas com opção **Só contorno** e espessura.
- **Linha (L):** arraste para traçar; Shift trava o ângulo; puxe o ponto do meio para curvar; Enter aplica.
- **Grade e régua (H):** guias que flutuam sobre o carro, sem pintar nada (grade, terços ou régua; distância, giro e espelho).

## Versão 0.7.1

- **Gerar template de skin:** cria uma pasta nova (`pegasu_template`) com a lataria toda branca, sem nada da skin anterior.
- Preview do pincel sem riscos brancos pela lataria.
- Balde usa por padrão a mesma cor do pincel (Recolorir).
- Cópia espelhada de imagem e texto mantém a mesma inclinação dos dois lados.
- Opacidade da sombra do texto não mexe nas letras.
- Quadrado também pode ser esticado.
- Grade em pé e solta da lataria, com colunas, linhas e face (lado, frente, cima).
- Texturas visíveis por fora usam sempre a resolução cheia.

## Baixar o programa
Aba **Actions** → execução mais recente com ✓ → **Artifacts** → `PEGASU-Studio-win64`.

## Licença
MS-PL. Leitura de KN5 baseada em [AcTools](https://github.com/gro-ove/actools) (gro-ove).

## 0.8.0

- Linha (L) vira objeto: mover, apagar, espelhar, contorno, sombra e "Editar curva". A linha pendente fica presa ao carro.
- Contorno e sombra para imagens, textos, formas, linhas e traços editáveis (painel Ajustar).
- Template: branco só no mapa UV, preto ao redor.
- Alinhar à câmera: a moldura acompanha a pintura na lataria.
- Espelho: a cópia mantém a mesma inclinação.
- Exibir > Cores reais (sem sombra).

## 0.8.1

- Seletor de cor pequeno nos recursos de cor (contorno, sombra, tingir, recolorir, texto).
- A ferramenta de texto já pega o texto para aplicar.
- Template com fundo cinza suave fora do mapa UV.

## 0.9.0

- Código reorganizado em módulos; nenhuma função muda.

## Onde fica cada coisa (src/PegasuStudio)

| Pasta | Conteúdo |
|---|---|
| `Model` | Objetos, camadas e ferramentas |
| `Painting` | Pintura nas texturas, histórico, efeitos, simetria, UV |
| `Rendering` | Desenho 3D (Direct3D 11) |
| `Images` | Imagens, inventário e formatos |
| `Files` | Carros, KN5, skins e projetos |
| `Editor` | Tela do editor: `Input`, `Objects`, `Tools`, `Panels`, `Files` |
| `Controls` | Controles de interface reutilizáveis |
| `Home` | Tela inicial |
| `Tests` | Teste automático |

## 0.9.1

- Corrigido o fechamento ao abrir projeto ou skin salva em BC7.
- Balde respeita as peças escolhidas; área do adesivo pode ser escolhida sem peça escolhida.
- Espelho no teto e no capô; adesivo no meio não duplica em cima de si.
- Menos travamentos ao aplicar e redimensionar objetos.
