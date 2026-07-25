esse overlay tem por ideia principal servir como um utilitário para o jogar de POE2
dentre as caracteristicas, temos: 
1) lore - ver a historia do jogo, como um timeline. ela deve ser apresentada a medida que aquele personagem descobre o andamento do jogo. para isso, precisaremos montar um db local, para conseguir registrar o progresso da campanha do jogador, para então ter certeza do que já foi visto/feito antes de passar o lore.
2) self story: criar um lore por char. a ideia, é que quando um novo char for detectado, seja dado a opção de escolher um background para o char, e a partir dai ele seja preenchido dinamicamente, com os feitos e eventos que o player realizou. a historia vai ser incremental, e deve se manter fiel ao mundo do jogo e arquétipo definido.
3) assistente - aqui, é um profissional de POE2 ajudando o player. usando Path of Building 2 (projeto que permite simular a matematica do game), esse assistente ajuda o player a escolher runas, melhorar dps ou sobrevivencia, etc
4) trade - ferramenta para localizar upgrades na loja
5) Codex - banco de dados com a história/lore de cada personagem, facção, cidade, terminologia, efeito, e tudo o mais sobre o jogo. um jeito rapido de localizar qualquer coisa dentro do jogo
6) statistics - xp por hora, preço de itens/currencies, mortes por mapa, etc.


a resolver
1) o client.txt hoje é nossa principal fonte de informação sobre o que esta acontecendo dentro do jogo. precisamos encontrar outra forma de extrair mais informação, sem necessariamente ficar contra os termos da GGG (ninguem quer banimento). Me pergunto se um OCR pode identificar os dados do mapa onde o player esta (quanto aperta tab, no canto superior direito aparece detalhes do mapa atual), e com isso obter um pouco de detalhes mais ricos. também seria interessante obter isso sobre feitos notaveis, inimigos enfrentados, talvez usando reconhecimento de imagem - banco de dados do principais inimigos, etc


