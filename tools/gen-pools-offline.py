# Offline bootstrap for data/letters-pool.json and data/pool-gifts.json (templated, no model calls).
# The richer GPT-written pool comes from tools/gen-letter-pool.ps1.
import json, random
random.seed(2026)
# gift: (en title, image prompt, {lang: phrase})
G = [
 ("Red bicycle with a bell","a small red children's bicycle with a silver bell, black tyres and a front basket",
  dict(en="a red bicycle with a bell",pl="czerwony rower z dzwonkiem",de="ein rotes Fahrrad mit Klingel",no="en rød sykkel med ringeklokke",es="una bicicleta roja con timbre",fr="un vélo rouge avec une sonnette")),
 ("Robot dinosaur that roars","a green robot dinosaur toy with glowing orange eyes and silver joints",
  dict(en="a robot dinosaur that roars",pl="robota dinozaura, który ryczy",de="einen Roboter-Dino, der brüllt",no="en robotdinosaur som brøler",es="un dinosaurio robot que ruge",fr="un dinosaure robot qui rugit")),
 ("Every book about dragons","a stack of five illustrated hardcover books with dragons on the spines",
  dict(en="every book about dragons",pl="wszystkie książki o smokach",de="alle Bücher über Drachen",no="alle bøkene om drager",es="todos los libros de dragones",fr="tous les livres sur les dragons")),
 ("Ice skates, white with laces","a pair of white figure ice skates with long laces and shiny steel blades",
  dict(en="white ice skates with laces",pl="białe łyżwy ze sznurówkami",de="weiße Schlittschuhe mit Schnürsenkeln",no="hvite skøyter med lisser",es="patines de hielo blancos con cordones",fr="des patins à glace blancs avec des lacets")),
 ("Headphones with little anchors","navy blue over-ear headphones decorated with small white anchors",
  dict(en="headphones with little anchors",pl="słuchawki z małymi kotwicami",de="Kopfhörer mit kleinen Ankern",no="hodetelefoner med små ankre",es="unos auriculares con anclas pequeñas",fr="un casque avec des petites ancres")),
 ("An Azure ninja raccoon plush","a plush raccoon toy wearing a blue ninja mask and a tiny blue belt",
  dict(en="a ninja raccoon plush in blue",pl="pluszowego szopa ninja w niebieskim",de="einen Plüsch-Waschbären als Ninja",no="en ninja-vaskebjørn i plysj",es="un mapache ninja de peluche azul",fr="un raton laveur ninja en peluche bleu")),
 ("A wooden chess set","a wooden chess board with carved light and dark wooden pieces set up",
  dict(en="a wooden chess set",pl="drewniane szachy",de="ein Schachspiel aus Holz",no="et sjakkspill i tre",es="un ajedrez de madera",fr="un jeu d'échecs en bois")),
 ("Drums, loud ones","a small red drum kit with two drums, a brass cymbal and wooden sticks",
  dict(en="drums, really loud ones",pl="perkusję, głośną",de="ein Schlagzeug, ein lautes",no="trommer, høye trommer",es="una batería, muy ruidosa",fr="une batterie, une bruyante")),
 ("A rocket to visit the Moon","a white and red toy rocket with three fins and round porthole windows",
  dict(en="a rocket to visit the Moon",pl="rakietę, żeby polecieć na Księżyc",de="eine Rakete, um zum Mond zu fliegen",no="en rakett så jeg kan dra til månen",es="un cohete para ir a la Luna",fr="une fusée pour aller sur la Lune")),
 ("Skateboard with flames","a wooden skateboard with orange flame graphics and green wheels",
  dict(en="a skateboard with flames on it",pl="deskorolkę z płomieniami",de="ein Skateboard mit Flammen",no="et skateboard med flammer",es="un monopatín con llamas",fr="un skateboard avec des flammes")),
 ("A small guitar","a small acoustic children's guitar in natural wood with six strings",
  dict(en="a small guitar",pl="małą gitarę",de="eine kleine Gitarre",no="en liten gitar",es="una guitarra pequeña",fr="une petite guitare")),
 ("A castle with a drawbridge","a grey toy castle with four towers, red flags and a wooden drawbridge",
  dict(en="a castle with a drawbridge",pl="zamek ze zwodzonym mostem",de="eine Burg mit Zugbrücke",no="et slott med vindebro",es="un castillo con puente levadizo",fr="un château avec un pont-levis")),
 ("Paints, all the colours","an open wooden box of watercolour paints in every colour with three brushes",
  dict(en="paints in all the colours",pl="farby we wszystkich kolorach",de="Farben in allen Farben",no="maling i alle farger",es="pinturas de todos los colores",fr="de la peinture de toutes les couleurs")),
 ("A sled faster than my brother's","a varnished wooden sled with red metal runners and a rope",
  dict(en="a sled faster than my brother's",pl="sanki szybsze niż brata",de="einen Schlitten, schneller als der von meinem Bruder",no="en kjelke som er raskere enn brorens",es="un trineo más rápido que el de mi hermano",fr="une luge plus rapide que celle de mon frère")),
 ("A plush puppy","a soft brown plush puppy with floppy ears and a red collar",
  dict(en="a puppy (a toy one is OK)",pl="pieska (może być pluszowy)",de="einen Hund (ein Plüschhund geht auch)",no="en valp (en kosevalp er greit)",es="un perrito (de peluche vale)",fr="un chiot (en peluche, ça va)")),
 ("A wooden toy train","a wooden toy train with a red engine and three colourful wagons",
  dict(en="a wooden train",pl="drewniany pociąg",de="eine Holzeisenbahn",no="et tog i tre",es="un tren de madera",fr="un train en bois")),
 ("A big box of building bricks","a large box of colourful plastic building bricks with a small house on top",
  dict(en="a big box of building bricks",pl="duże pudło klocków",de="eine große Kiste Bausteine",no="en stor boks med byggeklosser",es="una caja grande de bloques",fr="une grande boîte de briques")),
 ("A doll with a yellow dress","a soft fabric doll with braided hair and a yellow dress",
  dict(en="a doll with a yellow dress",pl="lalkę w żółtej sukience",de="eine Puppe mit gelbem Kleid",no="en dukke med gul kjole",es="una muñeca con vestido amarillo",fr="une poupée avec une robe jaune")),
 ("A telescope to see the stars","a small blue telescope on a wooden tripod",
  dict(en="a telescope to see the stars",pl="teleskop, żeby oglądać gwiazdy",de="ein Teleskop für die Sterne",no="et teleskop for å se stjernene",es="un telescopio para ver las estrellas",fr="un télescope pour voir les étoiles")),
 ("A football like the real ones","a classic black and white leather football",
  dict(en="a real football",pl="prawdziwą piłkę do nogi",de="einen echten Fußball",no="en ekte fotball",es="un balón de fútbol de verdad",fr="un vrai ballon de foot")),
 ("A unicorn plush","a white plush unicorn with a golden horn and a rainbow mane",
  dict(en="a unicorn",pl="jednorożca",de="ein Einhorn",no="en enhjørning",es="un unicornio",fr="une licorne")),
 ("A remote control car","a red remote control racing car with big black tyres and a silver remote",
  dict(en="a remote control car",pl="samochód zdalnie sterowany",de="ein ferngesteuertes Auto",no="en radiostyrt bil",es="un coche teledirigido",fr="une voiture télécommandée")),
 ("A science kit with crystals","a box science kit with test tubes and purple crystals",
  dict(en="a science kit to grow crystals",pl="zestaw do hodowania kryształów",de="einen Experimentierkasten mit Kristallen",no="et forskersett med krystaller",es="un kit de ciencia con cristales",fr="un kit de science avec des cristaux")),
 ("A warm hat with a pompom","a knitted red and white winter hat with a big pompom",
  dict(en="a warm hat with a pompom",pl="ciepłą czapkę z pomponem",de="eine warme Mütze mit Bommel",no="en varm lue med dusk",es="un gorro calentito con pompón",fr="un bonnet chaud avec un pompon")),
 ("A kite shaped like a dragon","a red and gold kite shaped like a dragon with a long tail",
  dict(en="a dragon kite",pl="latawiec w kształcie smoka",de="einen Drachen in Drachenform",no="en drage formet som en drage",es="una cometa con forma de dragón",fr="un cerf-volant en forme de dragon")),
 ("A tablet for drawing","a white drawing tablet with a stylus pen",
  dict(en="a tablet to draw on",pl="tablet do rysowania",de="ein Tablet zum Malen",no="et nettbrett til å tegne på",es="una tableta para dibujar",fr="une tablette pour dessiner")),
 ("A teddy bear","a soft honey-brown teddy bear with a red ribbon",
  dict(en="a teddy bear",pl="misia",de="einen Teddybären",no="en teddybjørn",es="un osito de peluche",fr="un ours en peluche")),
 ("Roller skates with lights","a pair of pink roller skates with light-up wheels",
  dict(en="roller skates with lights in the wheels",pl="wrotki ze świecącymi kółkami",de="Rollschuhe mit leuchtenden Rollen",no="rulleskøyter med lys i hjulene",es="patines con luces en las ruedas",fr="des rollers avec des roues lumineuses")),
 ("A puzzle with 1000 pieces","a box of a 1000-piece jigsaw puzzle with a mountain picture on the lid",
  dict(en="a puzzle with 1000 pieces",pl="puzzle z 1000 elementów",de="ein Puzzle mit 1000 Teilen",no="et puslespill med 1000 brikker",es="un puzle de 1000 piezas",fr="un puzzle de 1000 pièces")),
 ("A pirate ship","a wooden toy pirate ship with black sails and a small cannon",
  dict(en="a pirate ship",pl="statek piracki",de="ein Piratenschiff",no="et piratskip",es="un barco pirata",fr="un bateau pirate")),
 ("A game console","a sleek white game console with a matching controller",
  dict(en="a PlayStation 5",pl="PlayStation 5",de="eine PlayStation 5",no="en PlayStation 5",es="una PlayStation 5",fr="une PlayStation 5")),
 ("A microscope","a small white and blue children's microscope with glass slides",
  dict(en="a microscope",pl="mikroskop",de="ein Mikroskop",no="et mikroskop",es="un microscopio",fr="un microscope")),
 ("A dollhouse","a three-storey wooden dollhouse with a red roof and tiny furniture",
  dict(en="a dollhouse",pl="domek dla lalek",de="ein Puppenhaus",no="et dukkehus",es="una casa de muñecas",fr="une maison de poupée")),
 ("A plush kitten","a soft grey plush kitten with green eyes",
  dict(en="a kitten (a toy one)",pl="kotka (pluszowego)",de="ein Kätzchen (aus Plüsch)",no="en kattunge (en kosekatt)",es="un gatito (de peluche)",fr="un chaton (en peluche)")),
 ("A snowboard","a small blue snowboard with white snowflake graphics",
  dict(en="a snowboard",pl="snowboard",de="ein Snowboard",no="et snøbrett",es="una tabla de snowboard",fr="un snowboard")),
 ("A magic set","a black magic set box with a top hat, wand and cards",
  dict(en="a magic set with a wand",pl="zestaw magika z różdżką",de="einen Zauberkasten mit Zauberstab",no="et magisett med tryllestav",es="un set de magia con varita",fr="un kit de magie avec une baguette")),
 ("A scooter","a silver kick scooter with green wheels",
  dict(en="a scooter",pl="hulajnogę",de="einen Roller",no="en sparkesykkel",es="un patinete",fr="une trottinette")),
 ("A tent for the garden","a small orange camping tent for children",
  dict(en="a tent for the garden",pl="namiot do ogrodu",de="ein Zelt für den Garten",no="et telt til hagen",es="una tienda de campaña para el jardín",fr="une tente pour le jardin")),
 ("Binoculars for birds","a pair of green binoculars with a neck strap",
  dict(en="binoculars to watch birds",pl="lornetkę do oglądania ptaków",de="ein Fernglas für Vögel",no="en kikkert til fugler",es="unos prismáticos para ver pájaros",fr="des jumelles pour les oiseaux")),
 ("A piano keyboard","a small electronic piano keyboard with 37 keys",
  dict(en="a piano",pl="pianino",de="ein Klavier",no="et piano",es="un piano",fr="un piano")),
]
assert len(G)==40
names = dict(
 en=[("UK","Freya"),("UK","Oliver"),("US","Ava"),("US","Noah"),("CA","Liam"),("US","Mia"),("UK","Amelia"),("CA","Emma")],
 pl=[("PL","Zosia"),("PL","Ola"),("PL","Hania"),("PL","Emil"),("PL","Maja"),("PL","Kuba"),("PL","Antek"),("PL","Lena")],
 de=[("DE","Jonas"),("DE","Leon"),("DE","Mia"),("DE","Paul"),("DE","Lina"),("DE","Ben")],
 no=[("NO","Ingrid"),("NO","Olav"),("NO","Nora"),("NO","Jakob"),("SE","Elsa"),("DK","Freja"),("FI","Aino")],
 es=[("ES","Lucía"),("MX","Sofia"),("ES","Mateo"),("MX","Diego"),("BR","Lucas"),("ES","Martina")],
 fr=[("FR","Léa"),("FR","Hugo"),("FR","Chloé"),("NL","Sem"),("IT","Giulia"),("FR","Louis")],
)
T = dict(
 en=["Dear Santa, this year I wish for {g}. I promise to share it with my sister.","Hi Santa! I was good (mostly). Could I please have {g}? Say hi to the reindeer.","Dear Santa, I would really like {g} because my old one is broken. Thank you!","Santa, my wish is {g}. I helped my mum with the dishes every Sunday."],
 pl=["Drogi Mikołaju, w tym roku chciałabym {g}. Obiecuję się dzielić.","Kochany Mikołaju! Byłem grzeczny (prawie zawsze). Proszę o {g}. Pozdrów renifery!","Mikołaju, bardzo proszę o {g}, bo mój stary się zepsuł. Dziękuję!","Drogi Święty Mikołaju, marzę o {g}. Pomagałam mamie przy obiedzie."],
 de=["Lieber Weihnachtsmann, dieses Jahr wünsche ich mir {g}. Ich verspreche, es zu teilen.","Hallo Weihnachtsmann! Ich war (fast immer) brav. Bitte bring mir {g}.","Lieber Weihnachtsmann, ich hätte so gern {g}, weil mein altes kaputt ist. Danke!"],
 no=["Kjære julenisse, i år ønsker jeg meg {g}. Jeg lover å dele.","Hei nissen! Jeg har vært snill (nesten hele tiden). Kan jeg få {g}?","Kjære nissen, jeg vil så gjerne ha {g}. Hils reinsdyrene!"],
 es=["Querido Papá Noel, este año quiero {g}. Prometo compartirlo con mi hermano.","¡Hola Papá Noel! Me he portado bien (casi siempre). ¿Me traes {g}?","Querido Papá Noel, me encantaría {g}. ¡Gracias y saludos a los renos!"],
 fr=["Cher Père Noël, cette année je voudrais {g}. Je promets de partager.","Bonjour Père Noël ! J'ai été sage (presque toujours). Est-ce que je peux avoir {g} ?","Cher Père Noël, j'aimerais beaucoup {g}. Merci et bisous aux rennes !"],
)
N = dict(
 en="Santa, I want {g} and I want it NOW. My brother is stupid, give him nothing or else.",
 pl="Mikołaju, chcę {g} i to natychmiast. Mój brat jest głupi, ukarz go albo pożałujesz.",
 de="Weihnachtsmann, ich will {g}, und zwar SOFORT. Mein Bruder ist dumm, bestraf ihn, sonst!",
 no="Nissen, jeg vil ha {g} NÅ. Broren min er dum, straff ham ellers blir jeg sint.",
 es="Papá Noel, quiero {g} YA. Mi hermano es tonto, castígalo o verás.",
 fr="Père Noël, je veux {g} TOUT DE SUITE. Mon frère est idiot, punis-le sinon gare à toi.",
)
letters=[]
langs=list(T.keys())
for i in range(300):
    lang=langs[i%6]
    gi=random.randrange(40)
    title,prompt,ph=G[gi]
    country,name=random.choice(names[lang])
    naughty = (i % 20 == 7)
    text=(N[lang] if naughty else random.choice(T[lang])).format(g=ph[lang])
    letters.append(dict(text=text,language=lang,country=country,childName=name,naughty=naughty,giftTitle=title))
pool=[]
variants=["", " in bright colours", " with a gift tag", " slightly worn and loved", " brand new and shiny"]
for v in range(5):
    for gi,(title,prompt,ph) in enumerate(G):
        pool.append(dict(giftTitle=title,imagePrompt=prompt+variants[v]))
import os
root=os.path.join(os.path.dirname(os.path.abspath(__file__)), '..', 'data') + os.sep
json.dump(letters,open(root+'letters-pool.json','w'),ensure_ascii=False,indent=1)
json.dump(pool,open(root+'pool-gifts.json','w'),ensure_ascii=False,indent=1)
print(len(letters),len(pool),sum(l['naughty'] for l in letters))
