using DriveMate.Simulator;

const int DefaultPort = 1502; // The standard Modbus port, 502, is left free for real devices.

int port = args.Length > 0 ? int.Parse(args[0]) : DefaultPort;

var servo = new SimulatedServo();
await using var server = new SimulatorServer(servo, port);

Console.WriteLine("DriveMate simulator: a software-only SD-100 servo drive (a made-up device).");
Console.WriteLine($"Listening on 127.0.0.1:{server.Port}, unit ID 1. No real hardware is involved.");

if (Console.IsInputRedirected)
{
    // Started by a script with no keyboard: run until the process is stopped.
    await Task.Delay(Timeout.Infinite);
}

Console.WriteLine("Keys: 4 = force fault F004, 2 = force fault F002, Q = quit.");
while (true)
{
    switch (Console.ReadKey(intercept: true).Key)
    {
        case ConsoleKey.D4:
            servo.InjectFault(SimulatedServo.FaultOvercurrent);
            Console.WriteLine("Forced fault F004 (overcurrent).");
            break;
        case ConsoleKey.D2:
            servo.InjectFault(SimulatedServo.FaultOverheating);
            Console.WriteLine("Forced fault F002 (overheating).");
            break;
        case ConsoleKey.Q:
            return;
    }
}
