using Jiten.Api.Services;

namespace Jiten.Api.Dtos;

public sealed record DeckKanjiListDto(DeckDto Deck, DeckDto? ParentDeck, KanjiDeckListPage Page);
