using System.Text;
using LlmTornado;
using LlmTornado.Agents;
using LlmTornado.Chat;
using LlmTornado.Chat.Models;

public class EditorialReview
{
    public string Status { get; set; } = "";
    public string Rationale { get; set; } = "";
    public List<string> RevisionTasks { get; set; } = new();
}

class Program
{
    static async Task Main()
    {
        TornadoApi api = new TornadoApi(new Uri("http://127.0.0.1:1234"));

        TornadoAgent writer = CreateWriterAgent(api);
        TornadoAgent editor = CreateEditorAgent(api);

        Console.WriteLine("=== AI Writing Pipeline ===");
        Console.WriteLine("Type /help for commands.");

        while (true)
        {
            Console.WriteLine();
            Console.Write("Enter a writing task (/exit to quit): ");
            string? task = Console.ReadLine()?.Trim();

            if (string.IsNullOrWhiteSpace(task))
                continue;

            if (task.Equals("/exit", StringComparison.OrdinalIgnoreCase))
                break;

            if (task.Equals("/help", StringComparison.OrdinalIgnoreCase))
            {
                ShowHelp();
                continue;
            }

            if (task.Equals("/clear", StringComparison.OrdinalIgnoreCase))
            {
                Console.Clear();
                Console.WriteLine("=== AI Writing Pipeline ===");
                Console.WriteLine("Type /help for commands.");
                continue;
            }

            string currentDraft = "";
            int maxRounds = 5;

            for (int round = 1; round <= maxRounds; round++)
            {
                if (round == 1)
                {
                    Conversation writerResult = await writer.Run($"""
                        Write a draft for this task:

                        {task}

                        Keep it clear, concise, and appropriate for beginner readers.
                        Output only the draft.
                        """);

                    currentDraft = writerResult.Messages.Last().Content ?? "";
                }

                WriteHeading($"DRAFT: ROUND {round}", ConsoleColor.Cyan);
                Console.WriteLine(currentDraft);
                Console.WriteLine();
                Console.WriteLine($"Word count: {CountWords(currentDraft)}");
                Console.WriteLine();

                Conversation editorResult = await editor.Run($"""
                    Review this draft for the following user task:

                    TASK:
                    {task}

                    DRAFT:
                    {currentDraft}
                    """);

                string editorResponse = editorResult.Messages.Last().Content ?? "";

                WriteHeading("EDITOR RESPONSE", ConsoleColor.Yellow);
                Console.WriteLine(editorResponse);
                Console.WriteLine();

                EditorialReview review = ParseReview(editorResponse);

                if (review.Status.Equals("READY", StringComparison.OrdinalIgnoreCase))
                {
                    WriteHeading("FINAL APPROVED DRAFT", ConsoleColor.Green);
                    Console.WriteLine(currentDraft);
                    Console.WriteLine();
                    Console.WriteLine($"Final word count: {CountWords(currentDraft)}");

                    SaveDraftToFile(currentDraft);
                    break;
                }

                if (review.Status.Equals("REVISE", StringComparison.OrdinalIgnoreCase))
                {
                    if (round == maxRounds)
                    {
                        WriteHeading("MAX ROUNDS REACHED - MOST RECENT DRAFT", ConsoleColor.Magenta);
                        Console.WriteLine(currentDraft);
                        Console.WriteLine();
                        Console.WriteLine($"Final word count: {CountWords(currentDraft)}");

                        SaveDraftToFile(currentDraft);
                        break;
                    }

                    string revisionText = review.RevisionTasks.Count > 0
                        ? string.Join(Environment.NewLine,
                            review.RevisionTasks.Select((taskItem, index) => $"{index + 1}. {taskItem}"))
                        : "1. Improve clarity.\n2. Add missing details.\n3. Make it more useful for beginners.";

                    Conversation revisedWriterResult = await writer.Run($"""
                        Revise the following draft based on the editor feedback.

                        ORIGINAL TASK:
                        {task}

                        CURRENT DRAFT:
                        {currentDraft}

                        EDITOR RATIONALE:
                        {review.Rationale}

                        REVISION TASKS:
                        {revisionText}

                        Produce a revised draft.
                        Output only the revised draft.
                        """);

                    currentDraft = revisedWriterResult.Messages.Last().Content ?? "";
                }
                else
                {
                    WriteHeading("EDITOR RESPONSE COULD NOT BE PARSED - STOPPING", ConsoleColor.Red);
                    Console.WriteLine("The editor did not return READY or REVISE in the expected format.");
                    Console.WriteLine();
                    Console.WriteLine("Most recent draft:");
                    Console.WriteLine(currentDraft);

                    SaveDraftToFile(currentDraft);
                    break;
                }
            }
        }
    }

    static TornadoAgent CreateWriterAgent(TornadoApi api)
    {
        return new TornadoAgent(
            client: api,
            model: new ChatModel("google/gemma-3-4b"),
            instructions: """
            You are a writing assistant for beginner readers.
            Write a clear, organized draft based on the user's request.
            Use simple language, stay focused on the topic, and keep the writing concise.
            Output only the draft.
            """
        );
    }

    static TornadoAgent CreateEditorAgent(TornadoApi api)
    {
        return new TornadoAgent(
            client: api,
            model: new ChatModel("google/gemma-3-4b"),
            instructions: """
            You are an editor reviewing writing for beginner readers.

            Your response must follow this exact format:

            STATUS: READY or REVISE
            RATIONALE: Write 1 short paragraph explaining your decision.
            REVISION TASKS: If the status is REVISE, provide exactly 3 specific revision tasks as a numbered list.
            If the status is READY, do not include revision tasks.

            Be strict about formatting.
            """
        );
    }

    static EditorialReview ParseReview(string editorResponse)
    {
        EditorialReview review = new EditorialReview();

        string[] lines = editorResponse
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

        bool collectingRationale = false;
        bool collectingTasks = false;
        StringBuilder rationaleBuilder = new StringBuilder();

        foreach (string rawLine in lines)
        {
            string line = rawLine.Trim();

            if (line.StartsWith("STATUS:", StringComparison.OrdinalIgnoreCase))
            {
                review.Status = line.Substring("STATUS:".Length).Trim().ToUpper();
                collectingRationale = false;
                collectingTasks = false;
            }
            else if (line.StartsWith("RATIONALE:", StringComparison.OrdinalIgnoreCase))
            {
                rationaleBuilder.Clear();
                rationaleBuilder.Append(line.Substring("RATIONALE:".Length).Trim());
                collectingRationale = true;
                collectingTasks = false;
            }
            else if (line.StartsWith("REVISION TASKS:", StringComparison.OrdinalIgnoreCase))
            {
                collectingRationale = false;
                collectingTasks = true;
            }
            else if (collectingTasks)
            {
                if (char.IsDigit(line.FirstOrDefault()))
                {
                    int dotIndex = line.IndexOf('.');
                    if (dotIndex >= 0 && dotIndex < line.Length - 1)
                    {
                        review.RevisionTasks.Add(line[(dotIndex + 1)..].Trim());
                    }
                    else
                    {
                        review.RevisionTasks.Add(line);
                    }
                }
            }
            else if (collectingRationale)
            {
                if (rationaleBuilder.Length > 0)
                    rationaleBuilder.Append(' ');

                rationaleBuilder.Append(line);
            }
        }

        review.Rationale = rationaleBuilder.ToString().Trim();
        return review;
    }

    static void ShowHelp()
    {
        Console.WriteLine("Commands:");
        Console.WriteLine("  /help   Show commands");
        Console.WriteLine("  /clear  Clear the screen");
        Console.WriteLine("  /exit   Quit the program");
    }

    static void WriteHeading(string text, ConsoleColor color)
    {
        Console.ForegroundColor = color;
        Console.WriteLine($"--- {text} ---");
        Console.ResetColor();
    }

    static int CountWords(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        return text.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Length;
    }

    static void SaveDraftToFile(string draft)
    {
        try
        {
            string fileName = $"FinalDraft_{DateTime.Now:yyyyMMdd_HHmmss}.txt";
            File.WriteAllText(fileName, draft);
            Console.WriteLine();
            Console.WriteLine($"Saved final draft to: {fileName}");
        }
        catch
        {
            Console.WriteLine();
            Console.WriteLine("Could not save the final draft to a file.");
        }
    }
}