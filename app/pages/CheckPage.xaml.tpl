<UserControl x:Class="CLASS" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
  <ScrollViewer VerticalScrollBarVisibility="Auto"><StackPanel Margin="36,12,36,28" MaxWidth="820" HorizontalAlignment="Left">
    <PageHeader Sub="Какое правило сработает для сайта и куда пойдёт трафик"/>
    <Grid Margin="0,0,0,10"><Grid.ColumnDefinitions><ColumnDefinition Width="*"/><ColumnDefinition Width="Auto"/></Grid.ColumnDefinitions>
      <TextBox Text="{Txt Routing.CheckHost}" Hint="Адрес сайта: youtube.com или https://example.org/page"/>
      <Button Grid.Column="1" Style="{StaticResource PrimaryButton}" Content="Проверить" Command="{Binding Routing.CheckSiteCmd}" IsEnabled="{Binding Routing.Idle}" Margin="8,0,0,0" Padding="18,6"/>
    </Grid>
    <Row Icon="E968" Title="Как в режиме TUN" Desc="В TUN адрес назначения известен ядру сразу; в режиме прокси — только имя сайта"><Toggle Bind="Routing.CheckTun"/></Row>
    <Border Style="{StaticResource Card}" Padding="18,14" Margin="0,10,0,0"><TextBlock Text="{Binding Routing.Verdict}" TextWrapping="Wrap" IsTextSelectionEnabled="True"/></Border>
    <TextBlock Text="Проверка повторяет порядок правил ядра sing-box и спрашивает у самого ядра, что лежит в наборах правил. Ничего не отправляется в сеть, кроме обычного запроса имени сайта." Style="{StaticResource Muted}" TextWrapping="Wrap" Margin="0,10,0,0"/>
  </StackPanel></ScrollViewer>
</UserControl>
